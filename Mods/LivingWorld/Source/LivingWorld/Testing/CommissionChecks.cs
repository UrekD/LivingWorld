using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>
    /// Plan "commissions": a merchant's order is paid from silver the faction set aside, never made from nothing. A poor faction is not offered
    /// the order; accepting sets the price aside (taken from the treasury once); delivery pays exactly the price and does not debit again; an
    /// order that ends any other way (lapse, a stale delivery letter, the merchant's death, a fallen faction, preparing for removal) gives the
    /// silver back; one order stays open across the save and reload with its silver intact.
    /// Handovers (H1-H9): an accepted order can be handed over by a caravan at the merchant's town, once, by order id, with the same rewards as the
    /// colony route, and the town restocks. Goods the colony offers itself are O1-O22. The quest checks (QuestChecks, Q0-Q8) run after them, in the same run.
    /// </summary>
    public static partial class CommissionChecks
    {
        private const float Rich = 100000f;
        internal static readonly List<string> problems = new List<string>();
        private static readonly List<Figure> made = new List<Figure>();
        private static int crossId = -1, crossFaction = -1, crossPrice;
        private static float crossTreasury, origTreasury;
        private static bool crossSnapshot;

        public static void Register()
        {
            // Live metrics (every plan; not part of the golden year lines).
            AutoTest.DailyMetrics.Add(() => TradeRequests.Summary());
            AutoTest.DailyMetrics.Add(() => $"commissions atTown={Commissions.StatDeliveredAtTown}");
            AutoTest.DailyMetrics.Add(() => PurchaseOrders.Summary());
            if (AutoTest.Plan != "commissions") return;
            AutoTest.OnBegin.Add(Run);
            QuestChecks.Register();
            PurchaseOrderChecks.Register();
            // The handover case across the save runs its hooks before the open order's (it asserts deltas around its own calls only).
            AutoTest.BeforeSave.Add(H8Snapshot);
            AutoTest.AfterReload.Add(H8AfterReload);
            AutoTest.BeforeSave.Add(OfferSnapshot);
            AutoTest.AfterReload.Add(OfferAfterReload);
            AutoTest.BeforeSave.Add(Snapshot);
            AutoTest.AfterReload.Add(AfterReload);
            AutoTest.BeforeSave.Insert(0, SuccessionBeforeSave);
            AutoTest.BeforeSave.Insert(1, SuccessionSaveClean);
            AutoTest.AfterReload.Add(SuccessionAfterReload);
            AutoTest.Checks.Add(() => problems);
        }

        internal static void Expect(bool ok, string what)
        {
            if (!ok) problems.Add("commissions: " + what);
        }

        /// <summary>A merchant of the town with a pawn of their own. The game may answer a plain request with a free world pawn, also one who is a figure
        /// already (a merchant of an earlier case): the roster takes nobody twice, and the case had no merchant.</summary>
        private static Figure NewMerchant(Faction faction, Settlement home)
        {
            Pawn p = NewPawn(faction);
            Find.WorldPawns.PassToWorld(p);
            Figure f = Figures.Register(p, FigureRole.Merchant, home);
            if (f != null) made.Add(f);
            return f;
        }

        internal static Pawn NewPawn(Faction faction) =>
            PawnGenerator.GeneratePawn(new PawnGenerationRequest(faction.RandomPawnKind(), faction, forceGenerateNewPawn: true, canGeneratePawnRelations: false));

        /// <summary>The figure roster is bounded (Figures.MaxFigures) and a case that needs several merchants must not fail on whatever the
        /// worlds before it left there. Idle test figures this run made (no open order, no feud, no bounty, not a kin or a rider) are forgotten
        /// until <paramref name="need"/> slots are free; the ones a case still judges are never touched.</summary>
        private static void FreeRosterRoom(int need)
        {
            while (LivingWorldComponent.Instance.figures.Count + need >= Figures.MaxFigures)
            {
                Figure idle = made.FirstOrDefault(f => f.status == FigureStatus.Active && f.Alive && f.commissionDef == null && f.commissionPrice <= 0
                    && !f.FeudOpen && f.role != FigureRole.Kin && !Riders.Riding(f) && Bounties.For(f) == null
                    && (f.pawn == null || Prisoners.RecordOf(f.pawn) == null));
                if (idle == null) return;
                Commissions.End(idle);
                made.Remove(idle);
                LivingWorldComponent.Instance.figures.Remove(idle);
            }
            Figures.ResetCache();
        }

        /// <summary>Runs <paramref name="body"/> while the merchant stands on the map, and sends them away again if they were away.</summary>
        internal static void While(Figure f, Map map, Action body)
        {
            bool away = !f.pawn.Spawned;
            if (away)
            {
                if (Find.WorldPawns.Contains(f.pawn)) Find.WorldPawns.RemovePawn(f.pawn);
                GenSpawn.Spawn(f.pawn, CellFinder.RandomClosewalkCellNear(map.Center, map, 8), map);
            }
            try
            {
                body();
            }
            finally
            {
                if (away) LeaveMap(f.pawn);
            }
        }

        private static List<ChoiceLetter_Commission> Letters(Figure f, bool delivery) =>
            Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_Commission>().Where(l => l.figureId == f.id && l.delivery == delivery).ToList();

        /// <summary>The merchant is on the colony map (through the real entry: an offer or a delivery letter follows).</summary>
        private static void Visit(Figure f, Settlement home, Map map)
        {
            Commissions.TestAlways = true;
            try
            {
                Commissions.Notify_MerchantOnMap(f, home, map);
            }
            finally
            {
                Commissions.TestAlways = false;
            }
        }

        /// <summary>Forty visits in the colony's first days, at an even chance or better each: no order. The clock is put back.</summary>
        private static void FirstDays(Figure f, Settlement home, Map map)
        {
            if (home.GetComponent<CompSettlementLife>() is not { } life || Commissions.PickGood(life) == null)
            {
                Log.Message("[LivingWorld:test] commissions first days: SKIP the town needs nothing the colony could make");
                return;
            }
            int now = Find.TickManager.TicksGame, asked = Commissions.StatOffers + Commissions.StatUnfunded;
            try
            {
                Find.TickManager.DebugSetTicksGame(Mathf.Min(now, Neighbourhood.FirstDays * GenDate.TicksPerDay - 1));
                for (int i = 0; i < 40; i++) Commissions.Notify_MerchantOnMap(f, home, map);
            }
            finally { Find.TickManager.DebugSetTicksGame(now); }
            Expect(Commissions.StatOffers + Commissions.StatUnfunded == asked && Letters(f, delivery: false).Count == 0, "a merchant brought an order in the colony's first days");
        }

        /// <summary>An order taken at a treasury of <see cref="Rich"/>: the letter accepted, the price (returned) set aside.</summary>
        private static int Take(Figure f, FactionState fs, Settlement home, Map map, string label)
        {
            fs.treasury = Rich;
            Visit(f, home, map);
            ChoiceLetter_Commission offer = Letters(f, delivery: false).FirstOrDefault();
            if (offer == null)
            {
                problems.Add($"commissions: {label}: a rich faction's merchant made no offer");
                return -1;
            }
            Commissions.Accept(offer);
            Find.LetterStack.RemoveLetter(offer);
            Expect(f.commissionDef == offer.thing && f.commissionPrice == offer.price, $"{label}: accepting did not open the order");
            Expect(fs.treasury == Rich - offer.price, $"{label}: accepting set aside {Rich - fs.treasury} of {offer.price}");
            return offer.price;
        }

        /// <summary>J1: the end-of-run verdict on made-up figures (the real one is read at the end of plan normal).</summary>
        private static void J1Verdict()
        {
            (string problem, string skip) v;
            v = BridgeChecks.CommissionVerdict("M", 2, alive: true, orderOpen: true, paid: -1);
            Expect(v.problem != null && v.skip == null, "j1: a merchant who is alive and was never paid is a problem");
            v = BridgeChecks.CommissionVerdict("M", 2, alive: true, orderOpen: false, paid: 0);
            Expect(v.problem != null && v.skip == null, "j1: a merchant who is alive and was paid nothing is a problem");
            v = BridgeChecks.CommissionVerdict("M", 2, alive: true, orderOpen: false, paid: 240);
            Expect(v.problem == null && v.skip == null, "j1: a paid delivery is fine");
            v = BridgeChecks.CommissionVerdict("M", 1, alive: true, orderOpen: true, paid: -1);
            Expect(v.problem != null && v.skip == null, "j1: a living merchant who has not come back fails delivery coverage");
            v = BridgeChecks.CommissionVerdict("M", 1, alive: true, orderOpen: false, paid: 240);
            Expect(v.problem != null && v.skip == null, "j1: payment alone does not prove a second visit");
            v = BridgeChecks.CommissionVerdict("M", 2, alive: false, orderOpen: false, paid: 0);
            Expect(v.problem == null && v.skip != null, "j1: a merchant killed on the map, the order over, is skipped by name, not failed");
            v = BridgeChecks.CommissionVerdict("M", 2, alive: false, orderOpen: true, paid: -1);
            Expect(v.problem != null && v.skip == null, "j1: a merchant who died with the order still open is a problem");
        }

        private static void Run()
        {
            J1Verdict();
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            comp.RebuildIndexes(seedMissing: true);
            Map map = Neighbourhood.Home;
            FactionState fs = comp.factionStates.FirstOrDefault(x => x.faction != null && !x.faction.defeated && FactionState.IsSimulated(x.faction) && x.settlements.Any(s => s.Active));
            Settlement home = fs?.settlements.First(s => s.Active).Settlement;
            if (map == null || fs == null || home == null || !LivingWorldMod.Settings.figures)
            {
                problems.Add($"commissions: no fixture (colony map {map != null}, faction town {home != null}, figures {LivingWorldMod.Settings.figures}): none of the cases ran");
                return;
            }
            origTreasury = fs.treasury;
            int now = Find.TickManager.TicksGame;
            int longAgo = now - GenDate.TicksPerDay * Commissions.DueDays * 2 - 1;

            // 1. A poor faction is offered no order (and it is counted).
            Figure poor = NewMerchant(fs.faction, home);
            if (poor == null)
            {
                problems.Add("commissions: no figure could be registered");
                return;
            }
            fs.treasury = 0f;
            int offers = Commissions.StatOffers, unfunded = Commissions.StatUnfunded;
            Visit(poor, home, map);
            Expect(Letters(poor, delivery: false).Count == 0, "a faction with an empty treasury was offered an order");
            Expect(Commissions.StatOffers == offers && Commissions.StatUnfunded == unfunded + 1, $"the refused offer was not counted (offers {Commissions.StatOffers - offers}, unfunded {Commissions.StatUnfunded - unfunded})");
            FirstDays(poor, home, map);
            // A faction without a state pays nobody (one the sim never gives a state: registering a merchant of a simulated faction makes its state).
            Faction stateless = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(x => !x.IsPlayer && !FactionState.IsSimulated(x) && comp.ExistingStateFor(x) == null && !x.defeated && x.def.humanlikeFaction && !x.def.pawnGroupMakers.NullOrEmpty());
            if (stateless != null && NewMerchant(stateless, home) is Figure outsider)
            {
                // A pawn made for a faction like the Ancients can end up in another one: the order is paid by the figure's faction, so name it outright.
                outsider.factionId = stateless.loadID;
                Visit(outsider, home, map);
                Expect(Letters(outsider, delivery: false).Count == 0, "a faction without a state was offered an order");
            }

            // 2. Two offers open at once, a treasury one silver short: refused; then funded, accepted once, the second offer drops without a second debit.
            Figure f = NewMerchant(fs.faction, home);
            fs.treasury = Rich;
            Visit(f, home, map);
            Visit(f, home, map);
            List<ChoiceLetter_Commission> offersOpen = Letters(f, delivery: false);
            Expect(offersOpen.Count == 2, $"two visits left {offersOpen.Count} offers");
            if (offersOpen.Count == 2)
            {
                fs.treasury = offersOpen[0].price - 1;
                Commissions.Accept(offersOpen[0]);
                Expect(f.commissionDef == null && fs.treasury == offersOpen[0].price - 1, "an order was taken at a treasury one silver short of the price");
                fs.treasury = Rich;
                Commissions.Accept(offersOpen[0]);
                Commissions.Accept(offersOpen[1]);
                Expect(fs.treasury == Rich - offersOpen[0].price && f.commissionPrice == offersOpen[0].price, $"two offers accepted: treasury {fs.treasury} (after one price {Rich - offersOpen[0].price}), order {f.commissionPrice}");
                foreach (ChoiceLetter_Commission l in offersOpen) Find.LetterStack.RemoveLetter(l);
            }

            // 3. Delivery pays exactly the price and the treasury is not debited again.
            int price = f.commissionDef != null ? f.commissionPrice : -1;
            if (price > 0)
            {
                BridgeChecks.Stock(map, f.commissionDef, f.commissionCount);
                Visit(f, home, map);
                ChoiceLetter_Commission delivery = Letters(f, delivery: true).FirstOrDefault();
                Expect(delivery != null, "no delivery letter with the goods in stock");
                if (delivery != null)
                {
                    float treasury = fs.treasury;
                    int silver = Demands.ColonySilver(map);
                    While(f, map, () => Commissions.Accept(delivery));
                    Find.LetterStack.RemoveLetter(delivery);
                    Expect(Demands.ColonySilver(map) - silver == price, $"delivery paid {Demands.ColonySilver(map) - silver} of {price}");
                    Expect(fs.treasury == treasury, $"delivery debited the treasury again ({treasury} -> {fs.treasury})");
                    Expect(f.commissionDef == null, "the order stayed open after delivery");
                }
            }

            // 4. An order that lapses gives the silver back.
            Figure lapsing = NewMerchant(fs.faction, home);
            if (Take(lapsing, fs, home, map, "lapse") > 0)
            {
                lapsing.commissionDue = longAgo;
                Commissions.DailyCheck(comp);
                Expect(lapsing.commissionDef == null && fs.treasury == Rich, $"a lapsed order left the treasury at {fs.treasury} of {Rich}");
            }

            // 5. A delivery letter that outlives its order pays nothing.
            Figure stale = NewMerchant(fs.faction, home);
            if (Take(stale, fs, home, map, "stale") > 0)
            {
                BridgeChecks.Stock(map, stale.commissionDef, stale.commissionCount);
                Visit(stale, home, map);
                ChoiceLetter_Commission late = Letters(stale, delivery: true).FirstOrDefault();
                Expect(late != null, "stale: no delivery letter with the goods in stock");
                Commissions.End(stale);
                Expect(fs.treasury == Rich, $"stale: the ended order left the treasury at {fs.treasury} of {Rich}");
                if (late != null)
                {
                    int silver = Demands.ColonySilver(map);
                    Commissions.Accept(late);
                    Find.LetterStack.RemoveLetter(late);
                    Expect(Demands.ColonySilver(map) == silver && fs.treasury == Rich, $"stale: a delivery letter paid an order that was gone (silver +{Demands.ColonySilver(map) - silver}, treasury {fs.treasury})");
                }
            }

            // 6. The merchant dies: the silver goes back.
            Figure dying = NewMerchant(fs.faction, home);
            if (Take(dying, fs, home, map, "death") > 0)
            {
                string off = "LW_Commission_MerchantGone".Translate(dying.name.Named("NAME"), dying.commissionCount.Named("COUNT"),
                    Commissions.Goods(dying.commissionDef, dying.commissionCount)).Resolve().StripTags();
                using var scope = new MessageScope();
                dying.pawn.Kill(null);
                Expect(dying.commissionDef == null && fs.treasury == Rich, $"the merchant's death left the treasury at {fs.treasury} of {Rich}");
                Expect(scope.Seen.Count(m => m.text.StripTags() == off) == 1, $"the merchant's death was told as {Describe(scope.Seen)}, expected once '{off}'");
            }

            // 7. The faction falls: the silver goes back (the state stays).
            Figure fallen = NewMerchant(fs.faction, home);
            if (Take(fallen, fs, home, map, "defeat") > 0)
            {
                fs.faction.defeated = true;
                try
                {
                    Commissions.DailyCheck(comp);
                }
                finally
                {
                    fs.faction.defeated = false;
                }
                Expect(fallen.commissionDef == null && fs.treasury == Rich, $"a fallen faction's order left the treasury at {fs.treasury} of {Rich}");
            }

            // 8. Preparing the save for removal: every open order ends with its silver back.
            Figure removed = NewMerchant(fs.faction, home);
            if (Take(removed, fs, home, map, "removal") > 0)
            {
                Commissions.Notify_PreparedForRemoval(comp);
                Expect(removed.commissionDef == null && fs.treasury == Rich, $"preparing for removal left the treasury at {fs.treasury} of {Rich}");
            }

            // 9. An order left open across the save: kept (see BeforeSave and AfterReload).
            Figure cross = NewMerchant(fs.faction, home);
            if (Take(cross, fs, home, map, "save") > 0)
            {
                cross.commissionDue = int.MaxValue / 2; // not due, not summoned, while the plan runs
                crossId = cross.id;
                crossFaction = fs.faction.loadID;
                made.Remove(cross);
            }
            // Handing an order over at the merchant's town (H1-H7, H9): before the sweep, their figures go into made.
            handoverCases = 0;
            List<FactionState> hFactions = HandoverFactions(comp);
            HandoverCases(comp, map, hFactions);
            // Selling an order on the spot (S1-S3): the merchants it makes go into made too.
            SellNowCases(comp, map, fs, home);
            // A full roster keeps a merchant who holds an order (P1-P4): their merchants go into made too.
            PruneCases(comp, map, fs, home);
            // Telling the player what happened to an order (M1-M6).
            MessageCases(comp, map, fs, home);
            // Goods the colony offers a merchant (O1-O15, O17-O22).
            OfferCases(comp, map, hFactions);
            foreach (Letter l in Find.LetterStack.LettersListForReading.Where(l => l is ChoiceLetter_Commission).ToList()) Find.LetterStack.RemoveLetter(l);
            comp.figures.RemoveAll(x => made.Contains(x));
            made.Clear();
            if (crossId < 0) fs.treasury = origTreasury;
            // H8 sets up after the sweep: its figures are not in made, nothing summons them, and it prefers a faction other than case 9's.
            HandoverAcrossSave(comp, map, hFactions, fs);
            OfferAcrossSave(comp, map, hFactions);
            Expect(offerCases == OffersTotal, $"offers: {offerCases} of {OffersTotal} cases completed");
            QuestChecks.Run();
            Log.Message($"[LivingWorld:test] commissions: cases done, {problems.Count} problems, {Commissions.StatUnfunded} unfunded handover cases={handoverCases}/{HandoverTotal} sell now cases={sellNowCases}/{SellNowTotal} prune cases={pruneCases}/{PruneTotal} messages cases={messageCases}/{MessagesTotal} offer cases={offerCases}/{OffersTotal} quests cases={QuestChecks.CasesDone}/{QuestChecks.CasesTotal}");
        }

        /// <summary>The figure with the open order: a retired one has handed it to their heir.</summary>
        private static Figure OpenOrder()
        {
            Figure f = Figures.ById(crossId);
            if (f != null && f.commissionDef == null) f = LivingWorldComponent.Instance.figures.FirstOrDefault(h => h.successorOf == f.id);
            return f != null && f.commissionDef != null ? f : null;
        }

        private static void Snapshot()
        {
            if (crossId < 0) return;
            Figure f = OpenOrder();
            FactionState fs = LivingWorldComponent.Instance.ExistingStateFor(LivingWorldComponent.Instance.FactionById(crossFaction));
            if (f == null || fs == null)
            {
                Log.Message("[LivingWorld:test] commissions: the order left open for the save is gone already (skipped)");
                return;
            }
            crossSnapshot = true;
            crossTreasury = fs.treasury;
            crossPrice = f.commissionPrice;
        }

        private static void AfterReload()
        {
            if (!crossSnapshot) return;
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Figure f = OpenOrder();
            FactionState fs = comp.ExistingStateFor(comp.FactionById(crossFaction));
            if (f == null || fs == null)
            {
                problems.Add("commissions: the open order or its faction was lost across the save");
                return;
            }
            Expect(f.commissionPrice == crossPrice, $"the open order's price changed across the save ({crossPrice} -> {f.commissionPrice})");
            Expect(fs.treasury == crossTreasury, $"the treasury changed across the save ({crossTreasury} -> {fs.treasury})");
            // Lapsing after the reload gives back exactly what was set aside before the save.
            f.commissionDue = Find.TickManager.TicksGame - GenDate.TicksPerDay * Commissions.DueDays * 2 - 1;
            Commissions.DailyCheck(comp);
            Expect(f.commissionDef == null && fs.treasury == crossTreasury + crossPrice, $"the order lapsed after the save left the treasury at {fs.treasury} of {crossTreasury + crossPrice}");
            Log.Message($"[LivingWorld:test] commissions: the order of {crossPrice} silver kept across the save and refunded after it");
            comp.figures.Remove(f);
            fs.treasury = origTreasury;
        }

        // ================= Handing an order over at the merchant's town =================

        private const int HandoverTotal = 9;
        private static int handoverCases;
        private static ThingDef parka;
        private static ThingDef Parka => parka ??= DefDatabase<ThingDef>.GetNamed("Apparel_Parka");

        /// <summary>A town the cases hand over at: a simulated faction's active town, the faction state, and what puts the relation back.</summary>
        private sealed class TownFixture
        {
            public FactionState fs;
            public CompSettlementLife life;
            public Settlement town => life.Settlement;
            public Action unrelax = () => { };
        }

        /// <summary>The factions with an active town a caravan can visit (never a permanent enemy), those not hostile to the colony first.</summary>
        private static List<FactionState> HandoverFactions(LivingWorldComponent comp) =>
            comp.factionStates.Where(x => x.faction != null && !x.faction.defeated && !x.faction.def.permanentEnemy && FactionState.IsSimulated(x.faction) && x.settlements.Any(s => s.Active))
                .OrderBy(x => x.faction.HostileTo(Faction.OfPlayer) ? 1 : 0).ToList();

        /// <summary>A hostile faction made neutral to the colony (fields only: nothing is announced); the returned action puts both sides back. Not hostile: untouched.</summary>
        internal static Action Relax(Faction f)
        {
            Faction player = Faction.OfPlayer;
            if (f == null || f.IsPlayer || !f.HostileTo(player)) return () => { };
            FactionRelation toPlayer = f.RelationWith(player), fromPlayer = player.RelationWith(f);
            (FactionRelationKind kindTo, int goodwillTo, FactionRelationKind kindFrom, int goodwillFrom) = (toPlayer.kind, toPlayer.baseGoodwill, fromPlayer.kind, fromPlayer.baseGoodwill);
            toPlayer.kind = fromPlayer.kind = FactionRelationKind.Neutral;
            toPlayer.baseGoodwill = fromPlayer.baseGoodwill = 0;
            return () =>
            {
                toPlayer.kind = kindTo;
                toPlayer.baseGoodwill = goodwillTo;
                fromPlayer.kind = kindFrom;
                fromPlayer.baseGoodwill = goodwillFrom;
            };
        }

        private static TownFixture MakeTown(FactionState fs)
        {
            CompSettlementLife life = fs.settlements.First(x => x.Active);
            return new TownFixture { fs = fs, life = life, unrelax = Relax(fs.faction) };
        }

        /// <summary>What a case may change of a town's market and standing, put back as it was (an unallocated flow array goes back to null).</summary>
        internal sealed class MarketSnap
        {
            private readonly CompSettlementLife life;
            private readonly float[] stock, imports, importsCopy, produced, producedCopy, perCapita, perCapitaCopy;
            private readonly float recentTrade, fame;

            public MarketSnap(CompSettlementLife life)
            {
                this.life = life;
                stock = (float[])life.stock.Clone();
                recentTrade = life.recentTrade;
                fame = life.fame;
                imports = life.importsDaily;
                importsCopy = (float[])imports?.Clone();
                produced = life.producedDaily;
                producedCopy = (float[])produced?.Clone();
                perCapita = life.productionPerCapita;
                perCapitaCopy = (float[])perCapita?.Clone();
            }

            public void Restore()
            {
                Array.Copy(stock, life.stock, Math.Min(stock.Length, life.stock.Length));
                life.recentTrade = recentTrade;
                life.fame = fame;
                life.importsDaily = imports;
                if (imports != null) Array.Copy(importsCopy, imports, importsCopy.Length);
                life.producedDaily = produced;
                if (produced != null) Array.Copy(producedCopy, produced, producedCopy.Length);
                life.productionPerCapita = perCapita;
                if (perCapita != null) Array.Copy(perCapitaCopy, perCapita, perCapitaCopy.Length);
            }
        }

        internal static Thing MakeGood(ThingDef def, int count, QualityCategory quality)
        {
            Thing t = ThingMaker.MakeThing(def, def.MadeFromStuff ? GenStuff.DefaultStuffFor(def) : null);
            t.stackCount = count;
            t.TryGetComp<CompQuality>()?.SetQuality(quality, ArtGenerationContext.Colony);
            return t;
        }

        internal static void GiveGoods(Caravan c, ThingDef def, int count, QualityCategory quality = QualityCategory.Normal)
        {
            while (count > 0)
            {
                Thing t = MakeGood(def, Mathf.Min(count, def.stackLimit), quality);
                count -= t.stackCount;
                CaravanInventoryUtility.GiveThing(c, t);
            }
        }

        /// <summary>A parked player caravan of one test colonist at the town's tile, with the goods (Normal quality unless a case says otherwise).</summary>
        internal static Caravan TownCaravan(Settlement t, params (ThingDef def, int count)[] goods)
        {
            Pawn p = RoadChecks.TempColonist();
            if (p == null) return null;
            Caravan c = RoadChecks.MakeCaravan(t.Tile, p);
            foreach ((ThingDef def, int count) in goods) GiveGoods(c, def, count);
            return c;
        }

        internal static int CaravanSilver(Caravan c) => CaravanInventoryUtility.AllInventoryItems(c).Where(t => t.def == ThingDefOf.Silver).Sum(t => t.stackCount);

        private static int Delivered(LivingWorldComponent comp, string defName) => comp.chronicle.entries.Count(e => e.defName == defName);

        private static void RemoveUnits(Map map, ThingDef def, int count)
        {
            foreach (Thing t in map.listerThings.ThingsOfDef(def).ToList())
            {
                if (count <= 0) break;
                if (!t.Spawned) continue;
                int take = Mathf.Min(count, t.stackCount);
                t.SplitOff(take).Destroy();
                count -= take;
            }
        }

        /// <summary>The handover commands life gives a caravan (through the override, never the helper).</summary>
        private static List<Command_Action> HandoverCommands(CompSettlementLife life, Caravan car)
        {
            string label = "LW_Handover_Label".Translate().Resolve();
            return life.GetCaravanGizmos(car).OfType<Command_Action>().Where(c => c.defaultLabel != null && c.defaultLabel.StartsWith(label)).ToList();
        }

        /// <summary>The command for this merchant's order: the one naming them, or the only one.</summary>
        private static Command_Action CommandFor(CompSettlementLife life, Caravan car, Figure f)
        {
            List<Command_Action> all = HandoverCommands(life, car);
            return all.FirstOrDefault(c => c.defaultLabel.Contains(f.name)) ?? (all.Count == 1 ? all[0] : null);
        }

        private static int OrdersAt(Settlement town) =>
            LivingWorldComponent.Instance.figures.Count(f => f.commissionDef != null && f.homeId == town.ID);

        private static Dialog_MessageBox OpenDialog(Command_Action cmd)
        {
            cmd.action();
            return Find.WindowStack.Windows.OfType<Dialog_MessageBox>().LastOrDefault();
        }

        private static void Confirm(Dialog_MessageBox d)
        {
            if (d == null) return;
            d.buttonAAction?.Invoke();
            Find.WindowStack.TryRemove(d, doCloseSound: false);
        }

        /// <summary>An open order for two parkas (what the merchant of the case ordered is replaced: the price stays what was set aside).</summary>
        private static Figure ParkaOrder(TownFixture t, Map map, string label, Figure f = null)
        {
            f ??= NewMerchant(t.fs.faction, t.town);
            if (f == null || Take(f, t.fs, t.town, map, label) <= 0)
            {
                problems.Add($"commissions: {label}: fixture: no order could be opened");
                return null;
            }
            f.commissionDef = Parka;
            f.commissionCount = 2;
            return f;
        }

        /// <summary>The letter an offer for the same goods would be (accepted, it opens a new order with a new id).</summary>
        private static ChoiceLetter_Commission OfferFor(Figure f, int price, bool delivery, int orderId)
        {
            var l = (ChoiceLetter_Commission)LetterMaker.MakeLetter(LWLetterDefOf.LW_Commission);
            l.figureId = f.id;
            l.thing = Parka;
            l.count = 2;
            l.price = price;
            l.delivery = delivery;
            l.orderId = orderId;
            return l;
        }

        private static void CheckRifles(Map map, Caravan caravan)
        {
            ThingDef rifle = DefDatabase<ThingDef>.GetNamed("Gun_BoltActionRifle");
            int before = Commissions.CountOn(map, rifle);
            var guns = new List<Thing>();
            Thing Place(QualityCategory quality = QualityCategory.Normal)
            {
                Thing gun = MakeGood(rifle, 1, quality);
                guns.Add(gun);
                if (!PlaceGoods(gun, map)) throw new InvalidOperationException("H5e: no room for a rifle");
                gun.SetForbidden(false, warnOnFail: false); // PlaceGoods sets them aside
                return gun;
            }
            try
            {
                Thing best = Place(QualityCategory.Excellent);
                Thing damaged = Place();
                damaged.HitPoints = Mathf.CeilToInt(0.9f * damaged.MaxHitPoints) - 1;
                Thing bound = Place();
                bound.TryGetComp<CompBiocodable>().CodeFor(caravan.PawnsListForReading[0]);
                Thing kept = Place();
                kept.SetForbidden(true, warnOnFail: false);
                Thing cheap = Place();
                cheap.HitPoints = Mathf.CeilToInt(0.9f * cheap.MaxHitPoints);
                Expect(Commissions.CountOn(map, rifle) == before + 3, "H5e: map preview counted damaged or bound rifles, or not the forbidden one");
                Expect(Handover.CheapestFirst(guns).SequenceEqual(new[] { cheap, best, kept }), "H5e: a forbidden rifle goes before one that is free, or the best before the cheapest");
                foreach (Thing gun in guns.Where(g => g != kept))
                {
                    gun.DeSpawn();
                    CaravanInventoryUtility.GiveThing(caravan, gun);
                }
                Expect(Handover.Count(caravan, rifle) == 2 && !Handover.Has(caravan, rifle, 3)
                    && Handover.Count(caravan, rifle, tradeRequest: true) == 4, "H5e: wrong commission or vanilla preview");
                Handover.Take(caravan, rifle, 1);
                Expect(cheap.Destroyed && !best.Destroyed && !bound.Destroyed && !damaged.Destroyed && kept.Spawned
                    && Handover.Count(caravan, rifle) == 1, "H5e: did not take just the cheapest eligible rifle");
            }
            finally
            {
                foreach (Thing gun in guns) if (!gun.Destroyed) gun.Destroy();
            }
        }

        private static void HandoverCases(LivingWorldComponent comp, Map map, List<FactionState> factions)
        {
            if (factions.Count == 0)
            {
                problems.Add("commissions: handover: fixture: no town of a faction a caravan can visit");
                return;
            }
            TownFixture t = MakeTown(factions[0]);
            handoverTownId = t.town.ID;
            float treasury0 = t.fs.treasury;
            var market = new MarketSnap(t.life);
            var caravans = new List<Caravan>();
            var letters = new HashSet<Letter>(Find.LetterStack.LettersListForReading);
            bool figuresWas = LivingWorldMod.Stored.figures;
            Caravan Make(params (ThingDef def, int count)[] goods)
            {
                Caravan c = TownCaravan(t.town, goods);
                if (c == null) problems.Add("commissions: handover: fixture: no test colonist");
                else caravans.Add(c);
                return c;
            }
            try
            {
                Faction other = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(x => x != t.fs.faction && !x.IsPlayer && !x.defeated && !x.HostileTo(Faction.OfPlayer) && FactionState.IsSimulated(x));
                Settlement elsewhere = Find.WorldObjects.SettlementBases.FirstOrDefault(x => x != t.town && x.Faction != Faction.OfPlayer && x.Tile != t.town.Tile);
                string parkaLabel = TradeRequestUtility.RequestedThingLabel(Parka, 2);
                int silverPrice;

                // H1 gizmo: through the override; at home with no goods, elsewhere, with the setting off, two merchants.
                Figure h1 = ParkaOrder(t, map, "H1");
                Caravan c1 = h1 == null ? null : Make();
                if (c1 != null)
                {
                    Command_Action cmd = CommandFor(t.life, c1, h1);
                    Expect(cmd != null, "H1a: no handover command at the merchant's town");
                    Expect(cmd != null && cmd.Disabled && cmd.disabledReason != null && cmd.disabledReason.Contains(parkaLabel), $"H1a: with no goods the command was not disabled for lacking '{parkaLabel}' (disabled {cmd?.Disabled}: {cmd?.disabledReason})");
                    Expect(HandoverCommands(t.life, c1).Count == OrdersAt(t.town), $"H1a: {HandoverCommands(t.life, c1).Count} commands for {OrdersAt(t.town)} open orders here");
                    Caravan away = elsewhere == null ? null : TownCaravan(elsewhere);
                    if (away != null)
                    {
                        caravans.Add(away);
                        Expect(HandoverCommands(t.life, away).Count == 0, "H1b: a caravan at another town was offered the handover");
                    }
                    else problems.Add("commissions: H1b: fixture: no other town");
                    LivingWorldMod.Stored.figures = false;
                    Expect(HandoverCommands(t.life, c1).Count == 0, "H1c: the handover was offered with the figures setting off");
                    LivingWorldMod.Stored.figures = figuresWas;
                    Figure h1b = ParkaOrder(t, map, "H1d");
                    Caravan c1d = h1b == null ? null : Make((Parka, 4));
                    if (c1d != null)
                    {
                        List<Command_Action> cmds = HandoverCommands(t.life, c1d);
                        Command_Action a = CommandFor(t.life, c1d, h1), b = CommandFor(t.life, c1d, h1b);
                        Expect(cmds.Count == OrdersAt(t.town) && cmds.Count >= 2, $"H1d: {cmds.Count} commands for {OrdersAt(t.town)} open orders");
                        Expect(cmds.All(c => !c.groupable), "H1d: a handover command can be grouped");
                        Expect(a != null && b != null && a != b && a.defaultLabel.Contains(h1.name) && b.defaultLabel.Contains(h1b.name), "H1d: the commands do not name their merchants");
                        if (a != null && b != null && a != b)
                        {
                            Confirm(OpenDialog(b));
                            Expect(h1b.commissionDef == null && h1.commissionDef != null, $"H1d: confirming the second merchant's order settled {(h1b.commissionDef == null ? "it" : "nothing")} and left the first {(h1.commissionDef != null ? "open" : "settled too")}");
                            Confirm(OpenDialog(a));
                            Expect(h1.commissionDef == null, "H1d: confirming the first merchant's order did not settle it");
                        }
                    }
                }
                Commissions.End(h1);
                handoverCases++;

                // H2 deliver, H3 once only by id.
                Figure h2 = ParkaOrder(t, map, "H2");
                Caravan c2 = h2 == null ? null : Make((Parka, 3));
                if (c2 != null)
                {
                    // The merchant's own delivery letter (the colony route), made before the town route settles the order.
                    BridgeChecks.Stock(map, Parka, 2);
                    Visit(h2, t.town, map);
                    ChoiceLetter_Commission early = Letters(h2, delivery: true).FirstOrDefault();
                    Expect(early != null, "H3b: no delivery letter with the goods on the map");
                    silverPrice = h2.commissionPrice;
                    int orderId = h2.commissionId;
                    t.life.fame = 0f;
                    t.life.importsDaily = null;
                    float treasury = t.fs.treasury, stock = t.life.Stock(Commodities.Of(Parka)), recent = t.life.recentTrade;
                    int silver = CaravanSilver(c2), delivered = Commissions.StatDelivered, atTown = Commissions.StatDeliveredAtTown, entries = Delivered(comp, "LW_CommissionDelivered");
                    float units = Handover.Units(Parka, 2, out CommodityDef apparel);
                    var health = (t.life.sickKind, t.life.sickSince);
                    try
                    {
                        (t.life.sickKind, t.life.sickSince) = (SickKind.Plague, SimClock.Now - 3 * GenDate.TicksPerDay);
                        Expect(!Commissions.TownHandoverOpen(h2, Parka, out _, out _) && Commissions.TownHandoverOpen(h2, ThingDefOf.MealSimple, out _, out _)
                            && OpenMatters.RouteFor(h2, t.town) != OpenMatters.Collection.Town && CommandFor(t.life, c2, h2)?.Disabled == true,
                            "H2: the shut gate should accept meals but refuse parkas");
                        Expect(!Commissions.DeliverAtTown(h2.id, orderId, c2, t.town) && Handover.Count(c2, Parka) == 3
                            && CaravanSilver(c2) == silver && h2.commissionPrice == silverPrice && t.fs.treasury == treasury,
                            "H2: a refused handover changed the goods or payment");
                    }
                    finally { (t.life.sickKind, t.life.sickSince) = health; }
                    bool ok = Commissions.DeliverAtTown(h2.id, orderId, c2, t.town);
                    Expect(ok, "H2: DeliverAtTown refused an order with the goods in the caravan");
                    Expect(Handover.Count(c2, Parka) == 1, $"H2: {3 - Handover.Count(c2, Parka)} parkas were taken of 2");
                    Expect(CaravanSilver(c2) - silver == silverPrice, $"H2: the caravan was paid {CaravanSilver(c2) - silver} of {silverPrice}");
                    Expect(t.fs.treasury == treasury, $"H2: the treasury moved ({treasury} -> {t.fs.treasury})");
                    Expect(Mathf.Abs(t.life.Stock(apparel) - stock - units) < 1e-3f && units > 0f, $"H2: the town's stock rose by {t.life.Stock(apparel) - stock} of {units}");
                    Expect(Mathf.Abs(t.life.recentTrade - recent - units) < 1e-3f, $"H2: recent trade rose by {t.life.recentTrade - recent} of {units}");
                    Expect(t.life.importsDaily == null, "H2: the import flow was written (a receipt is not an import)");
                    Expect(Mathf.Abs(t.life.fame - 0.2f) < 1e-4f, $"H2: the town's view of the colony is {t.life.fame} after 0 (+0.2)");
                    Expect(h2.commissionDef == null, "H2: the order stayed open");
                    Expect(Commissions.StatDelivered == delivered + 1 && Commissions.StatDeliveredAtTown == atTown + 1, "H2: the delivery was not counted once as a delivery and once as one at a town");
                    Expect(Delivered(comp, "LW_CommissionDelivered") == entries + 1 && comp.chronicle.entries.Last().text.Contains(h2.homeName ?? "?"), "H2: no delivered entry naming the town");
                    // H3b: the delivery letter made before is gone, and answering it pays nothing.
                    Expect(early == null || !Find.LetterStack.LettersListForReading.Contains(early), "H3b: the earlier delivery letter was left on the stack after the town route settled the order");
                    if (early != null)
                    {
                        int colony = Demands.ColonySilver(map);
                        treasury = t.fs.treasury;
                        Commissions.Accept(early);
                        Find.LetterStack.RemoveLetter(early);
                        Expect(Demands.ColonySilver(map) == colony && t.fs.treasury == treasury && Commissions.CountOn(map, Parka) == 2, "H3b: the earlier letter paid an order that was settled elsewhere");
                    }
                    RemoveUnits(map, Parka, 2);
                    // H3a: a second call with the same ids.
                    silver = CaravanSilver(c2);
                    stock = t.life.Stock(apparel);
                    treasury = t.fs.treasury;
                    int parkas = Handover.Count(c2, Parka);
                    Expect(!Commissions.DeliverAtTown(h2.id, orderId, c2, t.town), "H3a: a second delivery of the same order was accepted");
                    Commissions.End(h2);
                    Commissions.DailyCheck(comp);
                    Expect(CaravanSilver(c2) == silver && t.life.Stock(apparel) == stock && Handover.Count(c2, Parka) == parkas && t.fs.treasury == treasury,
                        $"H3a: the second delivery moved something (silver {CaravanSilver(c2) - silver}, treasury {t.fs.treasury - treasury})");
                }
                handoverCases++;

                // H3c-e: an old letter and a new, identical order of the same merchant.
                Figure h3 = ParkaOrder(t, map, "H3c");
                if (h3 != null)
                {
                    BridgeChecks.Stock(map, Parka, 2);
                    Visit(h3, t.town, map);
                    ChoiceLetter_Commission old = Letters(h3, delivery: true).FirstOrDefault();
                    Expect(old != null, "H3c: no delivery letter with the goods on the map");
                    int price = h3.commissionPrice;
                    Commissions.End(h3);
                    t.fs.treasury = Rich;
                    Commissions.Accept(OfferFor(h3, price, delivery: false, orderId: -1));
                    Expect(h3.commissionDef == Parka && h3.commissionPrice == price && h3.commissionId >= 1, "H3c: the identical order was not opened");
                    int colony = Demands.ColonySilver(map);
                    float treasury = t.fs.treasury, fame = t.life.fame;
                    if (old != null)
                    {
                        Commissions.Accept(old);
                        Expect(Demands.ColonySilver(map) == colony && Commissions.CountOn(map, Parka) == 2 && t.fs.treasury == treasury && h3.commissionDef != null,
                            $"H3c: the old letter settled the new order (silver +{Demands.ColonySilver(map) - colony}, goods on the map {Commissions.CountOn(map, Parka)}, open {h3.commissionDef != null})");
                        Commissions.Decline(old);
                        Expect(h3.commissionDef != null && t.life.fame == fame && t.fs.treasury == treasury, "H3c: declining the old letter disappointed the new order");
                        Find.LetterStack.RemoveLetter(old);
                    }
                    // H3d: a letter from before orders had ids does not touch a new order.
                    ChoiceLetter_Commission legacy = OfferFor(h3, price, delivery: true, orderId: -1);
                    Commissions.Accept(legacy);
                    Commissions.Decline(legacy);
                    Expect(h3.commissionDef != null && Demands.ColonySilver(map) == colony && t.life.fame == fame && t.fs.treasury == treasury && Commissions.CountOn(map, Parka) == 2,
                        "H3d: a legacy letter settled or disappointed a new order");
                    // H3e: a legacy order and its legacy letter: paid exactly once.
                    h3.commissionId = -1;
                    While(h3, map, () => Commissions.Accept(legacy));
                    Expect(Demands.ColonySilver(map) - colony == price, $"H3e: a legacy order was paid {Demands.ColonySilver(map) - colony} of {price}");
                    Commissions.Accept(legacy);
                    Expect(Demands.ColonySilver(map) - colony == price, "H3e: a legacy order was paid twice");
                    RemoveUnits(map, Parka, 2);
                    Commissions.End(h3);
                }
                // H3f: a callback built for one order, run after another replaced it.
                Figure h3f = ParkaOrder(t, map, "H3f");
                Caravan c3f = h3f == null ? null : Make((Parka, 2));
                if (c3f != null)
                {
                    int price = h3f.commissionPrice;
                    Command_Action cmd = CommandFor(t.life, c3f, h3f);
                    Dialog_MessageBox dialog = cmd == null ? null : OpenDialog(cmd);
                    Expect(dialog != null, "H3f: the command opened no confirmation");
                    Commissions.End(h3f);
                    t.fs.treasury = Rich;
                    Commissions.Accept(OfferFor(h3f, price, delivery: false, orderId: -1));
                    int idY = h3f.commissionId, silver = CaravanSilver(c3f), parkas = Handover.Count(c3f, Parka);
                    float stock = t.life.Stock(Commodities.Of(Parka)), treasury = t.fs.treasury;
                    Confirm(dialog);
                    Expect(h3f.commissionDef == Parka && h3f.commissionId == idY, "H3f: the stale callback settled the new order");
                    Expect(CaravanSilver(c3f) == silver && Handover.Count(c3f, Parka) == parkas && t.life.Stock(Commodities.Of(Parka)) == stock && t.fs.treasury == treasury, "H3f: the stale callback moved goods, silver, stock or the treasury");
                    Commissions.End(h3f);
                }
                handoverCases++;

                RefusedPayment(t, Make((Parka, 2)), 1);
                RefusedPayment(t, Make((Parka, 2)), 2);
                RefusedPayment(t, Make((Parka, 2), (ThingDefOf.Silver, 13)), 2, lapse: true);

                // H4 the town changed hands.
                Figure h4 = ParkaOrder(t, map, "H4");
                Caravan c4 = h4 == null ? null : Make((Parka, 2));
                if (c4 != null && other != null)
                {
                    int price = h4.commissionPrice, orderId = h4.commissionId;
                    int silver = CaravanSilver(c4), parkas = Handover.Count(c4, Parka);
                    float treasury = t.fs.treasury;
                    Faction owner = t.town.Faction;
                    try
                    {
                        t.town.SetFaction(other);
                        string why = "LW_Handover_NotTheirs".Translate(t.town.Label.Named("HOME"), owner.Name.Named("FACTION")).Resolve();
                        var disabled = CommandFor(t.life, c4, h4);
                        Expect(disabled is { Disabled: true } && disabled.disabledReason == why, "H4: changed-owner command not disabled with reason");
                        Expect(Commissions.WhyNotAtTown(h4, t.town, c4) == why, "H4: missing changed-owner reason");
                        Expect(!Commissions.DeliverAtTown(h4.id, orderId, c4, t.town), "H4: an order was delivered to a town that changed hands");
                        Expect(CaravanSilver(c4) == silver && Handover.Count(c4, Parka) == parkas && h4.commissionDef == null,
                            "H4: the refusal moved property or left an open order");
                        Commissions.End(h4);
                        Expect(t.fs.treasury == treasury + price, $"H4: the ended order refunded {t.fs.treasury - treasury} of {price}");
                    }
                    finally { t.town.SetFaction(owner); }
                }
                else if (other == null) problems.Add("commissions: H4: fixture: no other faction");
                handoverCases++;

                // H5 the givable rule.
                Figure h5 = ParkaOrder(t, map, "H5");
                if (h5 != null)
                {
                    Caravan poor = Make();
                    if (poor != null)
                    {
                        GiveGoods(poor, Parka, 2, QualityCategory.Poor);
                        Command_Action cmd = CommandFor(t.life, poor, h5);
                        Expect(cmd != null && cmd.Disabled && Handover.Count(poor, Parka) == 0 && Handover.Count(poor, Parka, tradeRequest: true) == 0,
                            "H5a: Poor parkas counted towards an order");
                    }
                    Figure mixedOrder = ParkaOrder(t, map, "H5b");
                    Caravan mixed = mixedOrder == null ? null : Make();
                    if (mixed != null)
                    {
                        GiveGoods(mixed, Parka, 1, QualityCategory.Poor);
                        GiveGoods(mixed, Parka, 2, QualityCategory.Normal);
                        bool ok = Commissions.DeliverAtTown(mixedOrder.id, mixedOrder.commissionId, mixed, t.town);
                        Expect(ok && Handover.Count(mixed, Parka) == 0 && CaravanInventoryUtility.AllInventoryItems(mixed).Count(x => x.def == Parka) == 1, "H5b: the mixed delivery did not take exactly two parkas");
                    }
                    Commissions.End(mixedOrder);
                    Commissions.End(h5);
                }
                Apparel worn = (Apparel)MakeGood(Parka, 1, QualityCategory.Normal);
                Thing rotting = ThingMaker.MakeThing(ThingDefOf.MealSimple);
                try
                {
                    Expect(Handover.CanGive(worn), "H5c: a Normal parka cannot be given");
                    worn.WornByCorpse = true;
                    CompRottable rot = rotting.TryGetComp<CompRottable>();
                    if (rot != null) rot.RotProgress = rot.PropsRot.TicksToRotStart + 100f;
                    Expect(!Handover.CanGive(worn) && !Handover.CanFillRequest(worn) && rot != null && !Handover.CanGive(rotting), "H5c: wrong rule for corpse-worn apparel or rotting food");
                }
                finally
                {
                    worn.Destroy();
                    rotting.Destroy();
                }
                Caravan payee = Make();
                if (payee != null)
                {
                    int owed = 2 * ThingDefOf.Silver.stackLimit + 7, before = CaravanSilver(payee);
                    Handover.Pay(payee, owed);
                    Expect(CaravanSilver(payee) - before == owed && CaravanInventoryUtility.AllInventoryItems(payee).Where(x => x.def == ThingDefOf.Silver).All(x => x.stackCount <= x.def.stackLimit), "H5d: Pay paid the wrong amount or built a stack above the limit");
                }
                handoverCases++;

                if (Make() is Caravan rifles) CheckRifles(map, rifles);

                // H6 the colony route restocks the town as well.
                Figure h6 = ParkaOrder(t, map, "H6");
                if (h6 != null)
                {
                    BridgeChecks.Stock(map, Parka, 2);
                    Visit(h6, t.town, map);
                    ChoiceLetter_Commission letter = Letters(h6, delivery: true).FirstOrDefault();
                    Expect(letter != null, "H6: no delivery letter with the goods on the map");
                    if (letter != null)
                    {
                        t.life.fame = 0f;
                        t.life.importsDaily = null;
                        float stock = t.life.Stock(Commodities.Of(Parka)), units = Handover.Units(Parka, 2, out CommodityDef apparel);
                        While(h6, map, () => Commissions.Accept(letter));
                        Find.LetterStack.RemoveLetter(letter);
                        Expect(h6.commissionDef == null && Mathf.Abs(t.life.Stock(apparel) - stock - units) < 1e-3f && units > 0f, $"H6: the colony route moved the town's stock by {t.life.Stock(apparel) - stock} of {units}");
                        Expect(t.life.importsDaily == null, "H6: the colony route wrote the import flow");
                        Expect(Mathf.Abs(t.life.fame - 0.2f) < 1e-4f, $"H6: the town's view of the colony is {t.life.fame} after 0 (+0.2)");
                    }
                    RemoveUnits(map, Parka, 2);
                    Commissions.End(h6);
                }
                handoverCases++;

                // H7 an heir takes the order and its id.
                Figure h7 = ParkaOrder(t, map, "H7");
                Caravan c7 = h7 == null ? null : Make((Parka, 2));
                if (c7 != null)
                {
                    int orderId = h7.commissionId;
                    Figure heir = Careers.Retire(comp, h7);
                    if (heir == null) problems.Add("commissions: H7: fixture: the figure could not retire");
                    else
                    {
                        made.Add(heir);
                        Expect(orderId >= 1 && heir.commissionId == orderId, $"H7: the heir's order id is {heir.commissionId} of {orderId}");
                        Expect(Commissions.DeliverAtTown(heir.id, orderId, c7, t.town), "H7: the heir's order was not delivered");
                        Expect(!Commissions.DeliverAtTown(heir.id, orderId, c7, t.town), "H7: the heir's order was delivered twice");
                    }
                }
                handoverCases++;

                // H9 entry guards: with the goods present, none of these delivers or moves anything.
                Figure h9 = ParkaOrder(t, map, "H9");
                Caravan c9 = h9 == null ? null : Make((Parka, 2));
                if (c9 != null)
                {
                    int orderId = h9.commissionId;
                    void Refused(string what, Caravan car)
                    {
                        int silver = car == null ? 0 : CaravanSilver(car), parkas = car == null ? 0 : Handover.Count(car, Parka);
                        float treasury = t.fs.treasury;
                        Expect(!Commissions.DeliverAtTown(h9.id, orderId, car, t.town), $"H9: an order was delivered {what}");
                        Expect(h9.commissionDef != null && t.fs.treasury == treasury && (car == null || CaravanSilver(car) == silver && Handover.Count(car, Parka) == parkas), $"H9: the refused delivery {what} moved something");
                    }
                    comp.preparedForRemoval = true;
                    try
                    {
                        Refused("on a save prepared for removal", c9);
                    }
                    finally
                    {
                        comp.preparedForRemoval = false;
                    }
                    Refused("with no caravan", null);
                    Caravan wrongTile = elsewhere == null ? null : TownCaravan(elsewhere, (Parka, 2));
                    if (wrongTile != null)
                    {
                        caravans.Add(wrongTile);
                        Refused("by a caravan standing at another tile", wrongTile);
                    }
                    if (other != null)
                    {
                        // A new person: a world pawn taken again can be the faction's leader, and the clean-up destroys whoever it is.
                        Pawn stranger = NewPawn(other);
                        Caravan foreign = CaravanMaker.MakeCaravan(new[] { stranger }, other, t.town.Tile, addToWorldPawnsIfNotAlready: true);
                        caravans.Add(foreign);
                        GiveGoods(foreign, Parka, 2);
                        Refused("by a caravan of another faction", foreign);
                    }
                    LivingWorldMod.Stored.figures = false;
                    int price = h9.commissionPrice, beforeGoods = Handover.Count(c9, Parka), beforeSilver = CaravanSilver(c9);
                    float beforeTreasury = t.fs.treasury;
                    Expect(!Commissions.DeliverAtTown(h9.id, orderId, c9, t.town) && h9.commissionDef == null,
                        "H9: figures off did not close the order");
                    Commissions.End(h9);
                    Expect(t.fs.treasury == beforeTreasury + price && Handover.Count(c9, Parka) == beforeGoods && CaravanSilver(c9) == beforeSilver,
                        "H9: figures off changed cargo or refunded the wrong amount");
                    LivingWorldMod.Stored.figures = figuresWas;
                }
                handoverCases++;
            }
            finally
            {
                LivingWorldMod.Stored.figures = figuresWas;
                comp.preparedForRemoval = false;
                foreach (Caravan c in caravans) RoadChecks.DisposeCaravan(c);
                foreach (Letter l in Find.LetterStack.LettersListForReading.ToList()) if (!letters.Contains(l) && l is ChoiceLetter_Commission) Find.LetterStack.RemoveLetter(l);
                foreach (Window w in Find.WindowStack.Windows.Where(w => w is Dialog_MessageBox).ToList()) Find.WindowStack.TryRemove(w, doCloseSound: false);
                t.fs.treasury = treasury0;
                market.Restore();
                t.unrelax();
            }
        }

        // ---- H8: an order and a delivery letter across the save ----

        private static int h8Y = -1, h8X = -1, h8YOrder, h8XLetterOrder, h8Price, h8CaravanId = -1, h8FactionId = -1, h8Town = -1;
        private static float h8Treasury0;
        private static bool h8Set, h8SameFaction;
        private static Standing h8Original, h8Standing;

        /// <summary>
        /// Both sides of a faction's standing with the colony as plain values and the faction's id: <see cref="Restore"/> puts them back on whatever relation
        /// objects the faction has then (a reload makes new ones, so a closure over the old objects would restore nothing).
        /// </summary>
        internal sealed class Standing
        {
            private readonly int factionId;
            private readonly FactionRelationKind kindTo, kindFrom;
            private readonly int goodwillTo, goodwillFrom;

            public Standing(Faction f)
            {
                Faction player = Faction.OfPlayer;
                FactionRelation to = f.RelationWith(player), from = player.RelationWith(f);
                (factionId, kindTo, goodwillTo, kindFrom, goodwillFrom) = (f.loadID, to.kind, to.baseGoodwill, from.kind, from.baseGoodwill);
            }

            private Faction Current => Find.FactionManager.AllFactionsListForReading.FirstOrDefault(f => f.loadID == factionId);

            /// <summary>Both sides at this kind and goodwill (fields only: nothing is announced).</summary>
            public void Force(FactionRelationKind kind, int goodwill)
            {
                Faction player = Faction.OfPlayer;
                FactionRelation to = Current.RelationWith(player), from = player.RelationWith(Current);
                to.kind = from.kind = kind;
                to.baseGoodwill = from.baseGoodwill = goodwill;
            }

            public void Restore()
            {
                Faction f = Current;
                if (f == null) return;
                Faction player = Faction.OfPlayer;
                FactionRelation to = f.RelationWith(player), from = player.RelationWith(f);
                (to.kind, to.baseGoodwill, from.kind, from.baseGoodwill) = (kindTo, goodwillTo, kindFrom, goodwillFrom);
            }

            public bool Holds()
            {
                Faction f = Current;
                if (f == null) return false;
                Faction player = Faction.OfPlayer;
                FactionRelation to = f.RelationWith(player), from = player.RelationWith(f);
                return to.kind == kindTo && to.baseGoodwill == goodwillTo && from.kind == kindFrom && from.baseGoodwill == goodwillFrom;
            }

            public override string ToString() => $"{kindTo} {goodwillTo} / {kindFrom} {goodwillFrom}";

            /// <summary>What the standing is now, for a failure message.</summary>
            public string Now()
            {
                Faction f = Current;
                if (f == null) return "faction " + factionId + " missing";
                Faction player = Faction.OfPlayer;
                FactionRelation to = f.RelationWith(player), from = player.RelationWith(f);
                return $"{to.kind} {to.baseGoodwill} / {from.kind} {from.baseGoodwill}";
            }
        }

        private static void HandoverAcrossSave(LivingWorldComponent comp, Map map, List<FactionState> factions, FactionState caseNine)
        {
            h8Set = false;
            if (factions.Count == 0) return;
            FactionState fs = factions.FirstOrDefault(x => x != caseNine) ?? factions[0];
            // The standing goes into the save relaxed (neutral at 0) and is put back after the reload, from values. Its starting point is made one that relaxing changes
            // (neutral at +37, then hostile, which is what relaxing acts on), so that a restore that does nothing shows on every folder; the faction's real standing
            // (h8Original) is put back last.
            h8Original = new Standing(fs.faction);
            h8Original.Force(FactionRelationKind.Neutral, 37);
            h8Standing = new Standing(fs.faction);
            h8Standing.Force(FactionRelationKind.Hostile, -75);
            TownFixture t = MakeTown(fs);
            h8Treasury0 = fs.treasury;
            h8SameFaction = fs == caseNine;
            Figure gy = ParkaOrder(t, map, "H8y"), gx = ParkaOrder(t, map, "H8x");
            if (gy == null || gx == null)
            {
                h8Original.Restore();
                return;
            }
            foreach (Figure g in new[] { gy, gx }) g.commissionDue = int.MaxValue / 2;
            Caravan car = TownCaravan(t.town, (Parka, 2));
            if (car == null)
            {
                h8Original.Restore();
                problems.Add("commissions: H8: fixture: no test colonist");
                return;
            }
            BridgeChecks.Stock(map, Parka, 2);
            Visit(gx, t.town, map);
            ChoiceLetter_Commission letter = Letters(gx, delivery: true).FirstOrDefault();
            Expect(letter != null, "H8: no delivery letter for the order left open across the save");
            if (letter == null)
            {
                h8Original.Restore();
                return;
            }
            h8Y = gy.id;
            h8X = gx.id;
            h8Price = gy.commissionPrice;
            h8CaravanId = car.ID;
            h8FactionId = fs.faction.loadID;
            h8Town = t.town.ID;
            h8Set = true;
            handoverCases++;
            made.Remove(gy);
            made.Remove(gx);
        }

        private static void H8Snapshot()
        {
            if (!h8Set) return;
            Figure gy = Figures.ById(h8Y), gx = Figures.ById(h8X);
            ChoiceLetter_Commission letter = gx == null ? null : Letters(gx, delivery: true).FirstOrDefault();
            if (gy == null || letter == null || gy.commissionDef == null)
            {
                problems.Add("commissions: H8: the orders left open for the save are gone already");
                h8Set = false;
                h8Original.Restore();
                return;
            }
            h8YOrder = gy.commissionId;
            h8XLetterOrder = letter.orderId;
            Expect(h8YOrder >= 1 && h8XLetterOrder == gx.commissionId, $"H8: before the save the order id is {h8YOrder} and the letter carries {h8XLetterOrder} of {gx.commissionId}");
        }

        private static void H8AfterReload()
        {
            if (!h8Set) return;
            h8Set = false;
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            // What the fixture changed in the save (the faction's standing, both sides) is put back on this world's objects whatever else happens.
            bool standingHeld = false;
            string nowStanding = null;
            try
            {
                Map map = Neighbourhood.Home;
                Figure gy = Figures.ById(h8Y), gx = Figures.ById(h8X);
                Caravan car = Find.WorldObjects.Caravans.FirstOrDefault(c => c.ID == h8CaravanId);
                Settlement town = LivingWorldComponent.WorldObjectById(h8Town) as Settlement;
                FactionState fs = comp.ExistingStateFor(comp.FactionById(h8FactionId));
                if (gy == null || gx == null || car == null || town == null || fs == null || map == null)
                {
                    problems.Add($"commissions: H8: the figures, the caravan or the town were lost across the save (figures {gy != null}/{gx != null}, caravan {car != null}, town {town != null})");
                    return;
                }
                CompSettlementLife life = town.GetComponent<CompSettlementLife>();
                // Both deliveries below restock the town, raise its view of the colony and its recent trade: the market is put back afterwards.
                var market = new MarketSnap(life);
                (float[] stock0, float recent0, float fame0, bool imports0) = ((float[])life.stock.Clone(), life.recentTrade, life.fame, life.importsDaily != null);
                try
                {
                    ChoiceLetter_Commission letter = Letters(gx, delivery: true).FirstOrDefault();
                    Expect(gy.commissionId == h8YOrder, $"H8: the order id changed across the save ({h8YOrder} -> {gy.commissionId})");
                    Expect(letter != null && letter.orderId == h8XLetterOrder, $"H8: the delivery letter's order id changed across the save ({h8XLetterOrder} -> {letter?.orderId})");
                    Command_Action cmd = CommandFor(life, car, gy);
                    Expect(cmd != null && !cmd.Disabled, $"H8: after the reload the command is {(cmd == null ? "missing" : "disabled: " + cmd.disabledReason)}");
                    int silver = CaravanSilver(car);
                    float treasury = fs.treasury;
                    Expect(Commissions.DeliverAtTown(h8Y, gy.commissionId, car, town), "H8: after the reload the order was not delivered");
                    Expect(CaravanSilver(car) - silver == h8Price && fs.treasury == treasury, $"H8: delivered after the reload the caravan was paid {CaravanSilver(car) - silver} of {h8Price} (treasury {fs.treasury - treasury:+0;-0;0})");
                    Expect(!Commissions.DeliverAtTown(h8Y, gy.commissionId, car, town), "H8: the order was delivered twice after the reload");
                    Expect(CaravanSilver(car) - silver == h8Price, "H8: the second delivery paid again");
                    if (letter != null)
                    {
                        int colony = Demands.ColonySilver(map), owed = gx.commissionPrice;
                        While(gx, map, () => Commissions.Accept(letter));
                        Find.LetterStack.RemoveLetter(letter);
                        Expect(Demands.ColonySilver(map) - colony == owed && owed > 0, $"H8: the delivery letter paid {Demands.ColonySilver(map) - colony} of {owed} after the reload");
                        Commissions.Accept(letter);
                        Expect(Demands.ColonySilver(map) - colony == owed, "H8: the delivery letter paid twice after the reload");
                    }
                }
                finally
                {
                    RoadChecks.DisposeCaravan(car);
                    comp.figures.Remove(gy);
                    comp.figures.Remove(gx);
                    RemoveUnits(map, Parka, 2);
                    if (!h8SameFaction) fs.treasury = h8Treasury0;
                    market.Restore();
                }
                Expect(life.stock.SequenceEqual(stock0) && life.recentTrade == recent0 && life.fame == fame0 && (life.importsDaily != null) == imports0,
                    $"H8: the town's market was not put back (recent trade {recent0} -> {life.recentTrade}, fame {fame0} -> {life.fame}, import flow {imports0} -> {life.importsDaily != null}, stock {(life.stock.SequenceEqual(stock0) ? "same" : "changed")})");
            }
            finally
            {
                h8Standing.Restore();
                standingHeld = h8Standing.Holds();
                nowStanding = h8Standing.Now();
                h8Original.Restore();
            }
            Expect(standingHeld, $"H8: the colony's standing with the faction was not put back after the reload (wanted {h8Standing}, found {nowStanding})");
            Log.Message("[LivingWorld:test] commissions: the handover order and its letter kept their ids across the save");
        }
    }
}
