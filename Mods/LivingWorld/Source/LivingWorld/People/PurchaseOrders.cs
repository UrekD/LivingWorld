using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>How an order ended. Never saved.</summary>
    public enum PurchaseEnd : byte { Delivered, Declined, Lapsed, MerchantGone, TownChanged, Hostile, SwitchedOff, Removal }

    /// <summary>
    /// Goods the colony ordered from a visiting merchant's town: set aside from the town's spare stores when the order is placed, brought on a later ordinary visit of the
    /// same merchant, paid for when they arrive. Refers to the merchant and the town by id (names snapshotted).
    /// </summary>
    public class PurchaseOrder : IExposable
    {
        public int id, figureId = -1, townId = -1, ownerFactionId = -1;
        public string merchantName, townName;
        public CommodityDef commodity;
        public ThingDef thing, stuff;
        public int count, price, placedTick, expiresTick;
        public float units;

        public void ExposeData()
        {
            Scribe_Values.Look(ref id, "id");
            Scribe_Values.Look(ref figureId, "figure", -1);
            Scribe_Values.Look(ref townId, "town", -1);
            Scribe_Values.Look(ref ownerFactionId, "owner", -1);
            Scribe_Values.Look(ref merchantName, "merchant");
            Scribe_Values.Look(ref townName, "townName");
            Scribe_Defs.Look(ref commodity, "commodity");
            Scribe_Defs.Look(ref thing, "thing");
            Scribe_Defs.Look(ref stuff, "stuff");
            Scribe_Values.Look(ref count, "count");
            Scribe_Values.Look(ref price, "price");
            Scribe_Values.Look(ref placedTick, "placed");
            Scribe_Values.Look(ref expiresTick, "expires");
            Scribe_Values.Look(ref units, "units");
        }
    }

    public struct PurchaseQuote
    {
        public CommodityDef commodity;
        public ThingDef thing, stuff;
        public int count, price;
        public float units;
        /// <summary>Resolved and NAME-free; null = orderable.</summary>
        public string refusal;
        public bool Ok => refusal == null;
    }

    [DefOf]
    public static class LWPurchaseDefOf
    {
        public static LetterDef LW_Purchase;
        public static ChronicleEventDef LW_PurchaseDelivered;

        static LWPurchaseDefOf() => DefOfHelper.EnsureInitializedInCtor(typeof(LWPurchaseDefOf));
    }

    /// <summary>
    /// "Bring us five components next time": while a known merchant stands on the colony map the player can order a small bundle (cloth, components or medicine the
    /// town's people can make) out of their town's <b>spare</b> stores. The reservation is the town's own saved stock (taken at once, given back on every end but the delivery,
    /// never an import, never the trader's inventory); the price is a Normal-price trader's at the town, plus a premium, fixed when the order is placed and paid on arrival.
    /// Nothing is summoned: the merchant brings the goods on a later ordinary visit (the order only prefers the ordering town as the origin of that faction's next caravan).
    /// Play only: no order exists before a click, the daily check runs outside history, and nothing reachable from the history draws a random number.
    /// Every end goes through <see cref="End"/>, which removes the record first.
    /// </summary>
    public static class PurchaseOrders
    {
        public const float Premium = 1.25f, VanillaBuyMarkup = 1.4f, ReserveFactor = 1.2f, DeclineFame = 0.05f;
        public const int Days = 60, MaxOpen = 3;
        public static int StatPlaced, StatDelivered, StatReleased, StatRouted;
        /// <summary>Tests: delivery finds no cell.</summary>
        internal static bool TestNoRoom;

        private static List<CommodityDef> orderable;
        private static Texture2D icon;

        /// <summary>Orders can be placed, answered and routed now: the setting, the figures and the economy are on, the save is not prepared for removal, and no history is being made.</summary>
        public static bool Active
        {
            get
            {
                LivingWorldComponent comp = LivingWorldComponent.Instance;
                LivingWorldSettings s = LivingWorldMod.Settings;
                return comp != null && !comp.preparedForRemoval && !SimClock.InHistory && s.purchaseOrders && s.figures && s.simulateEconomy;
            }
        }

        private static int Now => Find.TickManager.TicksGame;

        /// <summary>The commodities that can be ordered, in the order they are offered (a def that did not load is left out).</summary>
        internal static IReadOnlyList<CommodityDef> Orderable
        {
            get
            {
                if (orderable != null) return orderable;
                var list = new List<CommodityDef>();
                foreach (string name in new[] { "LW_Textiles", "LW_Components", "LW_Medicine" })
                    if (DefDatabase<CommodityDef>.GetNamedSilentFail(name) is CommodityDef d) list.Add(d);
                return orderable = list;
            }
        }

        /// <summary>The faction's technology as the economy sees it; never makes a state.</summary>
        internal static TechLevel TechOf(Faction f)
        {
            if (f?.def == null) return TechLevel.Undefined;
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            return comp != null && comp.ExistingStateFor(f) != null ? KnowHow.Effective(f) : f.def.techLevel;
        }

        private static string Say(string key, params NamedArgument[] args) => key.Translate(args).Resolve();

        private static CompSettlementLife LifeOf(int townId) => (LivingWorldComponent.WorldObjectById(townId) as Settlement)?.GetComponent<CompSettlementLife>();

        private static string HomeLabel(PurchaseOrder o) => LivingWorldComponent.WorldObjectById(o.townId) is Settlement s ? s.Label : o.townName ?? "?";

        // ---- The quote ----

        /// <summary>The most advanced of the commodity's goods the town's people can make: the thing's tech level (none: any), a production above nothing, and one stack.</summary>
        internal static bool Makeable(CommodityDef c, TechLevel tech, out ThingDef thing, out int count)
        {
            thing = null;
            count = 0;
            if (c.ProductionTechFactor(tech) <= 0f) return false;
            foreach (CommissionGood g in c.commissionGoods)
            {
                ThingDef d = g.thing;
                if (d == null || g.count <= 0 || g.count > d.stackLimit || !WtlCompat.AllowsWorld(d)) continue;
                if (d.techLevel != TechLevel.Undefined && d.techLevel > tech) continue;
                if (thing == null || d.techLevel > thing.techLevel)
                {
                    thing = d;
                    count = g.count;
                }
            }
            return thing != null;
        }

        /// <summary>What the town would bring of this commodity and for how much, or why not. Pure: reads, never writes, never draws.</summary>
        internal static PurchaseQuote Quote(CompSettlementLife life, CommodityDef c, TechLevel tech)
        {
            var q = new PurchaseQuote { commodity = c };
            if (life == null || !life.Active)
            {
                q.refusal = Say("LW_Purchase_TownClosed", (life?.parent is Settlement t ? t.Label : "?").Named("HOME"));
                return q;
            }
            NamedArgument home = life.Settlement.Label.Named("HOME");
            // The targets are rebuilt at the first tick after a load: until then the reserve reads 1.
            if (life.consumptionPerCapita == null)
            {
                q.refusal = Say("LW_Purchase_NotReady", home);
                return q;
            }
            if (!Makeable(c, tech, out ThingDef thing, out int count))
            {
                q.refusal = Say("LW_Purchase_CannotMake", c.label.Named("THING"), home);
                return q;
            }
            ThingDef stuff = thing.MadeFromStuff ? GenStuff.DefaultStuffFor(thing) : null;
            q.thing = thing;
            q.stuff = stuff;
            q.count = count;
            q.units = Handover.Units(thing, count, out _);
            if (life.Stock(c) - ReserveFactor * life.TargetStock(c) < q.units)
            {
                q.refusal = Say("LW_Purchase_NoSurplus", thing.label.Named("THING"), home);
                return q;
            }
            float marketValue = thing.GetStatValueAbstract(StatDefOf.MarketValue, stuff);
            float price = count * marketValue * VanillaBuyMarkup * (1f + Find.Storyteller.difficulty.tradePriceFactorLoss) * MarketTrade.PlayerFactorAt(life, c, true) * Premium;
            q.price = Mathf.CeilToInt(price / 5f) * 5;
            return q;
        }

        // ---- Who may take an order ----

        /// <summary>The merchant stands on this colony map, is who they were (their faction, free, the town's merchant), and is not at odds with the colony.</summary>
        internal static bool MayTalk(Figure f, Map map)
        {
            if (f == null || map == null || !map.IsPlayerHome || f.role != FigureRole.Merchant || !f.Alive) return false;
            Pawn p = f.pawn;
            if (!p.Spawned || p.Map != map) return false;
            Faction faction = p.Faction;
            if (faction == null || faction.IsPlayer || faction.loadID != f.factionId || faction.HostileTo(Faction.OfPlayer) || p.IsPrisoner) return false;
            return Figures.FindFor(f.homeId, FigureRole.Merchant) == f;
        }

        /// <summary>The merchant's town, if it can sell to the colony: alive and active, still their faction's, not hostile.</summary>
        private static CompSettlementLife Supplier(Figure f)
        {
            if (LivingWorldComponent.WorldObjectById(f.homeId) is not Settlement s || s.Destroyed || s.Faction == null || s.Faction.loadID != f.factionId || s.Faction.HostileTo(Faction.OfPlayer)) return null;
            CompSettlementLife life = s.GetComponent<CompSettlementLife>();
            return life != null && life.Active ? life : null;
        }

        /// <summary>Why this merchant cannot take an order now (resolved text), or null.</summary>
        internal static string WhyNotOrder(Figure f, Map map)
        {
            NamedArgument name = (f?.name ?? "?").Named("NAME");
            if (!MayTalk(f, map)) return Say("LW_Purchase_CannotTalk", name);
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (ForFigure(f.id) is PurchaseOrder open) return Say("LW_Purchase_AlreadyOpen", name, open.count.Named("COUNT"), (open.thing?.label ?? "?").Named("THING"));
            if (comp.purchaseOrders.Count >= MaxOpen) return "LW_Purchase_TooMany".Translate(MaxOpen).Resolve();
            if (Supplier(f) == null) return Say("LW_Purchase_HomeGone", name, (f.homeName ?? "?").Named("HOME"));
            return null;
        }

        // ---- Placing ----

        /// <summary>One option per commodity (the quote, or why not); a quote opens a confirmation, optionally tied to a live trade window.</summary>
        internal static List<FloatMenuOption> MenuOptions(Figure f, Map map, Func<bool> stillCurrent = null)
        {
            var options = new List<FloatMenuOption>();
            if (!Active) return options;
            CompSettlementLife life = Supplier(f);
            foreach (CommodityDef c in Orderable)
            {
                PurchaseQuote q = Quote(life, c, life == null ? TechLevel.Undefined : TechOf(life.Settlement.Faction));
                if (!q.Ok)
                {
                    options.Add(new FloatMenuOption(q.refusal, null));
                    continue;
                }
                (int figureId, CommodityDef commodity, int price) = (f.id, c, q.price);
                string label = Say("LW_Purchase_Option", q.count.Named("COUNT"), q.thing.label.Named("THING"), q.price.Named("SILVER"));
                string confirm = Say("LW_Purchase_Confirm", f.name.Named("NAME"), q.count.Named("COUNT"), q.thing.label.Named("THING"), life.Settlement.Label.Named("HOME"), q.price.Named("SILVER"), Days.Named("DAYS"));
                options.Add(new FloatMenuOption(label, () =>
                {
                    if (stillCurrent?.Invoke() == false) return;
                    Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation(confirm, () =>
                    {
                        if (stillCurrent?.Invoke() != false) Place(figureId, commodity, price, map);
                    }));
                }));
            }
            return options;
        }

        private static void Refuse(string text) => MessageLines.Send(text, MessageTypeDefOf.RejectInput, historical: false);

        /// <summary>Everything is checked again (the confirmation may be old); the town's stock is debited by the goods' units and the record made. Null on refusal.</summary>
        internal static PurchaseOrder Place(int figureId, CommodityDef c, int quotedPrice, Map map)
        {
            if (!Active) return null;
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Figure f = Figures.ById(figureId);
            string why = WhyNotOrder(f, map);
            if (why != null)
            {
                Refuse(why);
                return null;
            }
            CompSettlementLife life = Supplier(f);
            PurchaseQuote q = c == null || !Orderable.Contains(c) ? default : Quote(life, c, TechOf(life.Settlement.Faction));
            if (q.thing == null && q.refusal == null) q.refusal = Say("LW_Purchase_Stale");
            if (!q.Ok)
            {
                Refuse(q.refusal);
                return null;
            }
            if (q.price != quotedPrice)
            {
                Refuse(Say("LW_Purchase_Stale"));
                return null;
            }
            life.stock[c.index] -= q.units;
            var o = new PurchaseOrder
            {
                id = comp.NextId(),
                figureId = f.id,
                townId = life.parent.ID,
                ownerFactionId = life.Settlement.Faction.loadID,
                merchantName = f.name,
                townName = life.Settlement.Label,
                commodity = c,
                thing = q.thing,
                stuff = q.stuff,
                count = q.count,
                price = q.price,
                placedTick = Now,
                expiresTick = Now + Days * GenDate.TicksPerDay,
                units = q.units,
            };
            comp.purchaseOrders.Add(o);
            StatPlaced++;
            MessageLines.Send(Say("LW_Purchase_Placed", f.name.Named("NAME"), q.count.Named("COUNT"), q.thing.label.Named("THING"), life.Settlement.Label.Named("HOME")), MessageTypeDefOf.PositiveEvent, historical: false);
            return o;
        }

        // ---- Finding records ----

        internal static PurchaseOrder ById(int id)
        {
            List<PurchaseOrder> list = LivingWorldComponent.Instance?.purchaseOrders;
            if (list == null) return null;
            foreach (PurchaseOrder o in list)
                if (o.id == id) return o;
            return null;
        }

        /// <summary>The merchant's open order. For the cap and the command only: a letter finds its order by id.</summary>
        internal static PurchaseOrder ForFigure(int figureId)
        {
            List<PurchaseOrder> list = LivingWorldComponent.Instance?.purchaseOrders;
            if (list == null) return null;
            foreach (PurchaseOrder o in list)
                if (o.figureId == figureId) return o;
            return null;
        }

        /// <summary>
        /// Whether the order still stands at tick <paramref name="now"/> (null), or how it ended. Pure. A merchant who is on a map or in a quest is not gone: only their
        /// identity counts (alive, their own faction, free, still their town's merchant).
        /// </summary>
        internal static PurchaseEnd? Validate(PurchaseOrder o, int now)
        {
            if (o.thing == null || o.commodity == null) return PurchaseEnd.Lapsed;
            Figure f = Figures.ById(o.figureId);
            if (f == null || !f.Alive) return PurchaseEnd.MerchantGone;
            Pawn p = f.pawn;
            if (p.Faction == null || p.Faction.loadID != f.factionId || p.IsPrisoner || Figures.FindFor(f.homeId, FigureRole.Merchant) != f) return PurchaseEnd.MerchantGone;
            if (LivingWorldComponent.WorldObjectById(o.townId) is not Settlement s || s.Destroyed || !s.Spawned || s.Faction == null || s.Faction.loadID != o.ownerFactionId) return PurchaseEnd.TownChanged;
            if (s.Faction.HostileTo(Faction.OfPlayer)) return PurchaseEnd.Hostile;
            if (now >= o.expiresTick) return PurchaseEnd.Lapsed;
            return null;
        }

        // ---- Ending ----

        /// <summary>
        /// The one exit. The record is removed first (a second end of the same record finds nothing); every end but the delivery gives the goods back to the town's stock
        /// (a town that is gone loses them); a declined order costs the town's goodwill; the order's letters go; the player is told (not when the mod is being removed).
        /// </summary>
        internal static void End(PurchaseOrder o, PurchaseEnd why)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (o == null || comp?.purchaseOrders == null || !comp.purchaseOrders.Remove(o)) return;
            if (why == PurchaseEnd.Delivered) StatDelivered++;
            else
            {
                StatReleased++;
                CompSettlementLife life = LifeOf(o.townId);
                if (life != null && life.initialized && o.commodity != null && o.commodity.index < life.stock.Length) life.stock[o.commodity.index] += o.units;
                if (why == PurchaseEnd.Declined && life != null) life.fame = Mathf.Clamp(life.fame - DeclineFame, -1f, 1f);
            }
            RemoveLetters(o.id);
            Tell(o, why);
        }

        private static void RemoveLetters(int orderId)
        {
            foreach (ChoiceLetter_Purchase l in Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_Purchase>().Where(l => l.orderId == orderId).ToList())
                Find.LetterStack.RemoveLetter(l);
        }

        private static void Tell(PurchaseOrder o, PurchaseEnd why)
        {
            string key = why switch
            {
                PurchaseEnd.Declined => "LW_Purchase_Declined",
                PurchaseEnd.Lapsed => "LW_Purchase_Lapsed",
                PurchaseEnd.MerchantGone or PurchaseEnd.TownChanged or PurchaseEnd.Hostile or PurchaseEnd.SwitchedOff => "LW_Purchase_Off",
                _ => null,
            };
            if (key == null) return;
            string text = Say(key, (o.merchantName ?? "?").Named("NAME"), HomeLabel(o).Named("HOME"), o.count.Named("COUNT"), (o.thing?.label ?? "?").Named("THING"));
            MessageLines.Send(text, why == PurchaseEnd.Declined ? MessageTypeDefOf.NeutralEvent : MessageTypeDefOf.NegativeEvent, historical: why != PurchaseEnd.Declined);
        }

        /// <summary>A figure's fate (death, capture, joining the colony, retirement, being forgotten): their order is off, whatever the setting.</summary>
        public static void Notify_FigureFate(Figure f)
        {
            if (f == null) return;
            if (ForFigure(f.id) is PurchaseOrder o) End(o, PurchaseEnd.MerchantGone);
        }

        // ---- The visit ----

        /// <summary>A known merchant was just swapped into their caravan on the colony map: their order, if still good, is offered for payment.</summary>
        public static void Notify_MerchantOnMap(Figure f, Settlement home, Map map)
        {
            if (!Active || f?.pawn == null || map == null || !f.pawn.Spawned || f.pawn.Map != map) return;
            PurchaseOrder o = ForFigure(f.id);
            if (o == null) return;
            PurchaseEnd? why = Validate(o, Now);
            if (why != null)
            {
                End(o, why.Value);
                return;
            }
            RemoveLetters(o.id);
            var letter = (ChoiceLetter_Purchase)LetterMaker.MakeLetter(LWPurchaseDefOf.LW_Purchase);
            letter.Label = "LW_Purchase_DeliveryLabel".Translate(f.name);
            letter.Text = "LW_Purchase_DeliveryText".Translate(f.name.Named("NAME"), o.count.Named("COUNT"), o.thing.label.Named("THING"), HomeLabel(o).Named("HOME"), o.price.Named("SILVER"));
            letter.lookTargets = f.pawn;
            letter.relatedFaction = f.pawn.Faction;
            letter.orderId = o.id;
            letter.figureId = f.id;
            letter.StartTimeout(GenDate.TicksPerDay);
            Find.LetterStack.ReceiveLetter(letter);
        }

        /// <summary>
        /// Pay and take the goods. False: the letter stays (not enough silver, no room). Everything is checked first and nothing moves until the goods are on the
        /// map; then the order closes, the silver is taken and the receipts are written (the commit places nothing, so a throw there cannot pay twice).
        /// </summary>
        internal static bool Accept(ChoiceLetter_Purchase l)
        {
            if (!Active) return true;
            PurchaseOrder o = ById(l.orderId);
            if (o == null) return true;
            PurchaseEnd? why = Validate(o, Now);
            if (why != null)
            {
                End(o, why.Value);
                return true;
            }
            Figure f = Figures.ById(o.figureId);
            Map map = f.pawn.Spawned ? f.pawn.Map : null;
            if (map == null || !map.IsPlayerHome)
            {
                Refuse(Say("LW_Purchase_Left", f.name.Named("NAME")));
                return true;
            }
            if (Demands.ColonySilver(map) < o.price)
            {
                Refuse("LW_Purchase_NotEnoughSilver".Translate(o.price).Resolve());
                return false;
            }
            List<Thing> goods = TributeGoods.Make(new TributeGoods.GoodsPlan { def = o.thing, stuff = o.stuff, count = o.count });
            if (goods.Count != 1 || !PlaceGoods(goods[0], map, f.pawn))
            {
                foreach (Thing t in goods)
                    if (!t.Spawned) t.Destroy();
                Refuse(Say("LW_Purchase_NoRoom"));
                return false;
            }
            try
            {
                Commit(o, f, map, goods[0]);
            }
            catch (Exception e)
            {
                LWLog.ErrorOnce("purchase delivery: " + e, 0x4c57b001);
            }
            return true;
        }

        private static void Commit(PurchaseOrder o, Figure f, Map map, Thing goods)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            (int price, int count, float units, ThingDef thing, int homeId) = (o.price, o.count, o.units, o.thing, o.townId);
            string home = HomeLabel(o);
            End(o, PurchaseEnd.Delivered);
            Demands.TakeColonySilver(map, price);
            if (comp.ExistingStateFor(comp.FactionById(f.factionId)) is FactionState fs) fs.treasury += price;
            if (LifeOf(homeId) is CompSettlementLife life) life.recentTrade += units;
            f.tradedSilver += price;
            ChronicleEventDef def = LWPurchaseDefOf.LW_PurchaseDelivered;
            comp.chronicle.Record(def, def.text.Formatted(f.name.Named("NAME"), home.Named("HOME"), Faction.OfPlayer.Name.Named("COLONY"), count.Named("COUNT"), thing.label.Named("THING")).Resolve(),
                Faction.OfPlayer, f.pawn?.Faction, LivingWorldComponent.WorldObjectById(homeId));
            MessageLines.Send(Say("LW_Purchase_Delivered", f.name.Named("NAME"), count.Named("COUNT"), thing.label.Named("THING"), home.Named("HOME"), price.Named("SILVER")), goods, MessageTypeDefOf.PositiveEvent);
        }

        /// <summary>The whole stack on an item-free cell near the trade drop spot, else near the merchant; never merged into another stack. False: nowhere.</summary>
        private static bool PlaceGoods(Thing goods, Map map, Pawn merchant)
        {
            if (TestNoRoom) return false;
            int count = goods.stackCount;
            Predicate<IntVec3> free = c => c.GetFirstItem(map) == null;
            bool Put(IntVec3 at) => GenPlace.TryPlaceThing(goods, at, map, ThingPlaceMode.Near, out Thing placed, null, free) && placed == goods && goods.Spawned && goods.stackCount == count;
            return Put(DropCellFinder.TradeDropSpot(map)) || (merchant != null && merchant.Spawned && Put(merchant.Position));
        }

        /// <summary>The player turns the goods away: the town takes them back and thinks less of the colony.</summary>
        internal static void Decline(ChoiceLetter_Purchase l)
        {
            if (!Active) return;
            PurchaseOrder o = ById(l.orderId);
            if (o != null && Validate(o, Now) == null) End(o, PurchaseEnd.Declined);
        }

        // ---- Routing ----

        /// <summary>The town of the faction's oldest open order whose merchant is free to come and which the colony can be reached from: the ordinary caravan comes from there. No draw.</summary>
        public static Settlement OriginFor(Faction f, Map map)
        {
            if (!Active || f == null || map == null) return null;
            int now = Now;
            foreach (PurchaseOrder o in LivingWorldComponent.Instance.purchaseOrders)
            {
                if (o.ownerFactionId != f.loadID || Validate(o, now) != null || Figures.ById(o.figureId) is not Figure m || !m.Available) continue;
                if (LivingWorldComponent.WorldObjectById(o.townId) is not Settlement s || !Find.WorldReachability.CanReach(s.Tile, map.Tile)) continue;
                StatRouted++;
                return s;
            }
            return null;
        }

        // ---- Daily, load, removal ----

        public static void DailyCheck(LivingWorldComponent comp)
        {
            if (comp.purchaseOrders == null || comp.purchaseOrders.Count == 0) return;
            bool active = Active;
            int now = Now;
            foreach (PurchaseOrder o in comp.purchaseOrders.ToList())
            {
                if (!active) End(o, PurchaseEnd.SwitchedOff);
                else if (Validate(o, now) is PurchaseEnd why) End(o, why);
            }
        }

        public static void Normalize(LivingWorldComponent comp)
        {
            comp.purchaseOrders ??= new List<PurchaseOrder>();
            comp.purchaseOrders.RemoveAll(o => o == null);
        }

        /// <summary>Preparing the save for removal: every open order ends, its goods back in the town's stock (nothing runs it afterwards).</summary>
        public static void Notify_PreparedForRemoval(LivingWorldComponent comp)
        {
            if (comp.purchaseOrders == null) return;
            foreach (PurchaseOrder o in comp.purchaseOrders.ToList()) End(o, PurchaseEnd.Removal);
        }

        // ---- The command ----

        /// <summary>The order command of a merchant standing on the colony map: none, or one (disabled with the reason when they cannot take an order now).</summary>
        internal static IEnumerable<Gizmo> Gizmos(Pawn p)
        {
            if (!Active || p == null || p.Map == null) yield break;
            Figure f = Figures.Of(p);
            Map map = p.Map;
            if (f == null || !MayTalk(f, map)) yield break;
            icon ??= LWIcons.OrderGoods;
            string home = Supplier(f)?.Settlement.Label ?? f.homeName ?? "?";
            var command = new Command_Action
            {
                defaultLabel = Say("LW_Purchase_Gizmo"),
                defaultDesc = Say("LW_Purchase_GizmoDesc", f.name.Named("NAME"), home.Named("HOME"), Days.Named("DAYS")),
                icon = icon,
                groupable = false,
                action = () => Find.WindowStack.Add(new FloatMenu(MenuOptions(f, map))),
            };
            string why = WhyNotOrder(f, map);
            if (why != null) command.Disable(why);
            yield return command;
        }

        internal static List<Gizmo> GizmosSafe(Pawn p)
        {
            try
            {
                return Gizmos(p).ToList();
            }
            catch (Exception e)
            {
                LWLog.ErrorOnce("purchase command: " + e, 0x4c57b002);
                return new List<Gizmo>();
            }
        }

        // ---- Legibility ----

        public static string InspectLine(Figure f)
        {
            if (!Active || f == null || ForFigure(f.id) is not PurchaseOrder o || Validate(o, Now) != null) return null;
            return Say("LW_Inspect_Purchase", HomeLabel(o).Named("HOME"), o.count.Named("COUNT"), o.thing.label.Named("THING"), o.price.Named("SILVER"),
                Mathf.Max(0, o.expiresTick - Now).ToStringTicksToPeriod(allowSeconds: false).Named("LEFT"));
        }

        public static string TownLine(CompSettlementLife life)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (!Active || comp?.purchaseOrders == null || comp.purchaseOrders.Count == 0) return null;
            int now = Now;
            List<string> lines = null;
            foreach (PurchaseOrder o in comp.purchaseOrders)
            {
                if (o.townId != life.parent.ID || Validate(o, now) != null) continue;
                (lines ??= new List<string>()).Add(Say("LW_Inspect_TownPurchase", (o.merchantName ?? "?").Named("NAME"), o.count.Named("COUNT"), o.thing.label.Named("THING")));
            }
            return lines == null ? null : string.Join("\n", lines);
        }

        public static string Summary() => $"purchases placed={StatPlaced} delivered={StatDelivered} released={StatReleased} routed={StatRouted} open={LivingWorldComponent.Instance?.purchaseOrders?.Count ?? 0}";
    }

    /// <summary>The delivery of an order: Pay (the silver is taken when the goods are set down), Reject, or Postpone. The letter holds the order's id and nothing else of it.</summary>
    public class ChoiceLetter_Purchase : ChoiceLetter
    {
        public int orderId = -1, figureId = -1;

        public override bool CanDismissWithRightClick => false;

        public override IEnumerable<DiaOption> Choices
        {
            get
            {
                PurchaseOrder o = PurchaseOrders.ById(orderId);
                if (ArchivedOnly || o == null)
                {
                    yield return Option_Close;
                    yield break;
                }
                yield return new DiaOption("LW_Purchase_Pay".Translate(o.price))
                {
                    action = () =>
                    {
                        // No silver or no room: the letter stays, so the colony can make room and answer again during the visit.
                        if (PurchaseOrders.Accept(this)) Find.LetterStack.RemoveLetter(this);
                    },
                    resolveTree = true,
                };
                yield return new DiaOption("RejectLetter".Translate())
                {
                    action = () =>
                    {
                        PurchaseOrders.Decline(this);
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
            Scribe_Values.Look(ref orderId, "order", -1);
            Scribe_Values.Look(ref figureId, "figure", -1);
        }
    }

    /// <summary>A merchant standing on the colony map gets the order command and the offer command (foreign gizmos are drawn like any other).</summary>
    [HarmonyPatch(typeof(Pawn), nameof(Pawn.GetGizmos))]
    public static class Patch_Pawn_GetGizmos_Purchase
    {
        public static void Postfix(Pawn __instance, ref IEnumerable<Gizmo> __result)
        {
            if (__result == null || __instance?.Faction is not Faction faction || faction.IsPlayer) return;
            if (__result is PurchaseGizmos existing && existing.Pawn == __instance) return;
            __result = new PurchaseGizmos(__result, __instance);
        }

        private sealed class PurchaseGizmos : IEnumerable<Gizmo>
        {
            private readonly IEnumerable<Gizmo> original;
            internal readonly Pawn Pawn;

            internal PurchaseGizmos(IEnumerable<Gizmo> original, Pawn pawn)
            {
                this.original = original;
                Pawn = pawn;
            }

            public IEnumerator<Gizmo> GetEnumerator()
            {
                bool offered = false;
                foreach (Gizmo gizmo in original)
                {
                    offered |= gizmo is GoodsOffers.OfferGoodsCommand;
                    yield return gizmo;
                }
                foreach (Gizmo gizmo in PurchaseOrders.GizmosSafe(Pawn)) yield return gizmo;
                if (!offered && GoodsOffers.CommandSafe(Pawn) is GoodsOffers.OfferGoodsCommand offer) yield return offer;
            }

            System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
        }
    }
}
