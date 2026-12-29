using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI.Group;

namespace LivingWorld.Testing
{
    /// <summary>Purchase orders: a merchant is asked for a bundle from the town's spare stores, the goods set aside and paid on a later
    /// visit; each case restores what it changed.</summary>
    public static class PurchaseOrderChecks
    {
        internal const int CasesTotal = 15;
        // The spec's numbers, written out here (not read from PurchaseOrders: a constant changed there must show).
        private const float Reserve = 1.2f;
        private const int MaxOpen = 3, OrderDays = 60;
        private static int casesDone;
        private static bool reached;
        private static readonly List<string> problems = new List<string>();
        private static readonly List<Action> undo = new List<Action>();
        private static readonly List<Figure> made = new List<Figure>();
        private static readonly List<Pawn> placedPawns = new List<Pawn>();
        private static readonly HashSet<int> usedTowns = new HashSet<int>(), relaxed = new HashSet<int>(), snapped = new HashSet<int>();
        // The subcases a case reached (its required ones are named in Run) and the named skips it took; the preference entries Dispatch
        // replaced.
        private static readonly HashSet<string> ran = new HashSet<string>(), skipped = new HashSet<string>();
        private static readonly Dictionary<int, int?> preferredWas = new Dictionary<int, int?>();

        private static Map map;
        private static CommodityDef textiles, components, medicine;
        private static List<ThingDef> deliverable;
        private static readonly FieldInfo messagesField = AccessTools.Field(typeof(Messages), "liveMessages");
        private static readonly FieldInfo randSeed = typeof(Rand).GetField("seed", BindingFlags.NonPublic | BindingFlags.Static);
        private static readonly FieldInfo randIterations = typeof(Rand).GetField("iterations", BindingFlags.NonPublic | BindingFlags.Static);

        private static LivingWorldComponent Comp => LivingWorldComponent.Instance;

        public static void Register()
        {
            if (AutoTest.Plan != "commissions") return;
            AutoTest.OnBegin.Add(Run);
            AutoTest.BeforeSave.Add(BeforeSave);
            AutoTest.AfterReload.Add(AfterReload);
            AutoTest.Checks.Add(Check);
        }

        private static IEnumerable<string> Check()
        {
            if (casesDone < CasesTotal) problems.Add($"purchases: only {casesDone} of {CasesTotal} cases reached their checks");
            return problems;
        }

        private static void Expect(bool ok, string what)
        {
            if (!ok) problems.Add("purchases: " + what);
        }

        private static void Fixture(string c, string what) => problems.Add($"purchases: {c}: fixture: {what}");

        private static bool Near(float a, float b, float eps = 1e-3f) => Mathf.Abs(a - b) <= eps;


        private sealed class Fix
        {
            public FactionState fs;
            public CompSettlementLife life;
            public Settlement Town => life.Settlement;
            public Faction Faction => fs.faction;
            public TechLevel Tech => PurchaseOrders.TechOf(Faction);
        }

        private static int Now => Find.TickManager.TicksGame;

        private static float Stock(Fix t, CommodityDef c) => t.life.stock[c.index];

        /// <summary>A town with no merchant yet (so the case never touches a real one), reachable from the colony, whose people can make
        /// the commodity; relaxed and its market noted for putting back.</summary>
        private static Fix PickTown(CommodityDef need = null, Func<Fix, bool> filter = null, bool restore = true)
        {
            var open = new HashSet<int>(Comp.figures.Where(f => f.commissionDef != null).Select(f => f.factionId));
            IEnumerable<Fix> all = Comp.factionStates
                .Where(x => x.faction != null && !x.faction.defeated && !x.faction.def.permanentEnemy && FactionState.IsSimulated(x.faction))
                .SelectMany(x => x.settlements.Where(s => s.Active && s.Settlement.Faction == x.faction && Find.WorldReachability.CanReach(s.Settlement.Tile, map.Tile)).Select(s => new Fix { fs = x, life = s }))
                .OrderBy(x => open.Contains(x.Faction.loadID) ? 1 : 0).ThenBy(x => x.Faction.HostileTo(Faction.OfPlayer) ? 1 : 0).ToList();
            foreach (Fix t in all)
            {
                if (usedTowns.Contains(t.Town.ID) || Figures.FindFor(t.Town.ID, FigureRole.Merchant) != null) continue;
                if (filter != null && !filter(t)) continue;
                if (t.life.consumptionPerCapita == null) SettlementEconomy.RecomputeProfile(t.life);
                if (need != null && !Makeable(t, need)) continue;
                usedTowns.Add(t.Town.ID);
                if (restore) Prepare(t);
                return t;
            }
            return null;
        }

        private static bool Makeable(Fix t, CommodityDef c)
        {
            float was = t.life.stock[c.index];
            t.life.stock[c.index] = 1e6f;
            bool ok = PurchaseOrders.Quote(t.life, c, t.Tech).Ok;
            t.life.stock[c.index] = was;
            return ok;
        }

        private static void Prepare(Fix t)
        {
            if (relaxed.Add(t.Faction.loadID)) undo.Add(CommissionChecks.Relax(t.Faction));
            if (!snapped.Add(t.Town.ID)) return;
            var snap = new CommissionChecks.MarketSnap(t.life);
            FactionState fs = t.fs;
            float treasury = fs.treasury;
            undo.Add(() =>
            {
                snap.Restore();
                fs.treasury = treasury;
            });
        }

        private static Figure Merchant(Fix t)
        {
            if (Figures.FindFor(t.Town.ID, FigureRole.Merchant) != null) return null;
            Pawn p = CommissionChecks.NewPawn(t.Faction); // never a free world pawn who is a figure already: the roster takes nobody twice
            Find.WorldPawns.PassToWorld(p);
            if (p.Faction != t.Faction) return null;
            Figure f = Figures.Register(p, FigureRole.Merchant, t.Town);
            if (f != null) made.Add(f);
            return f;
        }

        private static Figure Merchant(string c, Fix t)
        {
            Figure f = Merchant(t);
            if (f == null) Fixture(c, $"no merchant for {t.Town.Label}");
            return f;
        }

        private static void OnMap(Figure f)
        {
            Pawn p = f.pawn;
            if (p.Spawned) return;
            if (Find.WorldPawns.Contains(p)) Find.WorldPawns.RemovePawn(p);
            GenSpawn.Spawn(p, CellFinder.RandomClosewalkCellNear(map.Center, map, 8), map);
            placedPawns.Add(p);
        }

        private static void Leave(Figure f)
        {
            Pawn p = f.pawn;
            if (p.Spawned) p.DeSpawn();
            if (!p.Dead && !p.Discarded && !Find.WorldPawns.Contains(p)) Find.WorldPawns.PassToWorld(p);
        }

        /// <summary>Stock of the commodity for 3 orders over the reserve: the town has surplus to spare.</summary>
        private static void Surplus(Fix t, CommodityDef c)
        {
            float was = t.life.stock[c.index];
            t.life.stock[c.index] = 1e6f;
            PurchaseQuote q = PurchaseOrders.Quote(t.life, c, t.Tech);
            t.life.stock[c.index] = was;
            if (!q.Ok)
            {
                Fixture("surplus", $"{c.defName} at {t.Town.Label}: {q.refusal}");
                return;
            }
            t.life.stock[c.index] = Reserve * t.life.TargetStock(c) + 3f * q.units;
        }

        private static PurchaseOrder Placed(string c, Fix t, Figure f, CommodityDef commodity)
        {
            OnMap(f);
            Surplus(t, commodity);
            PurchaseQuote q = PurchaseOrders.Quote(t.life, commodity, t.Tech);
            PurchaseOrder o = q.Ok ? PurchaseOrders.Place(f.id, commodity, q.price, map) : null;
            if (o == null) Fixture(c, $"no order could be placed ({q.refusal})");
            return o;
        }

        /// <summary>Colony silver on the map is exactly <paramref name="n"/>: the stacks lying there are forbidden for the case and a stack
        /// of n is added.</summary>
        private static void Silver(Map m, int n)
        {
            var forbidden = new List<Thing>();
            foreach (Thing s in m.listerThings.ThingsOfDef(ThingDefOf.Silver).ToList())
                if (s.Spawned && !s.IsForbidden(Faction.OfPlayer))
                {
                    s.SetForbidden(true, warnOnFail: false);
                    forbidden.Add(s);
                }
            var added = new List<Thing>();
            for (int left = n; left > 0;)
            {
                Thing stack = ThingMaker.MakeThing(ThingDefOf.Silver);
                stack.stackCount = Mathf.Min(left, stack.def.stackLimit);
                left -= stack.stackCount;
                IntVec3 cell = CellFinder.RandomClosewalkCellNear(m.Center, m, 10);
                GenPlace.TryPlaceThing(stack, cell, m, ThingPlaceMode.Near, out Thing result, null, c => c.GetFirstItem(m) == null);
                added.Add(result ?? stack);
            }
            undo.Add(() =>
            {
                foreach (Thing s in added)
                    if (!s.Destroyed) s.Destroy();
                foreach (Thing s in forbidden)
                    if (!s.Destroyed && s.Spawned) s.SetForbidden(false, warnOnFail: false);
            });
            if (Demands.ColonySilver(m) != n) Fixture("silver", $"the colony has {Demands.ColonySilver(m)} silver on the map, wanted exactly {n}");
        }

        private static List<Thing> Delivered() => deliverable.SelectMany(d => ThingsOf(d)).ToList();

        private static List<Thing> ThingsOf(ThingDef def) => map.listerThings.ThingsOfDef(def).Where(t => t.Spawned).ToList();

        private static List<ChoiceLetter_Purchase> PurchaseLetters(int orderId = -1) =>
            Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_Purchase>().Where(l => orderId < 0 || l.orderId == orderId).ToList();

        private static void ClearMessages() => ((IList)messagesField.GetValue(null)).Clear();

        /// <summary>The live messages as they were: the case's out, the ones that were showing back.</summary>
        private static void RestoreMessages(List<object> before)
        {
            var live = (IList)messagesField.GetValue(null);
            live.Clear();
            foreach (object m in before) live.Add(m);
        }

        /// <summary>The archive as it was — the case's letters out (the stack archives each letter it receives), whatever was culled back
        /// in — put back as it is (Archive.Add would cull again).</summary>
        private static void RestoreArchive(List<IArchivable> before)
        {
            var kept = new HashSet<IArchivable>(before);
            List<IArchivable> list = Find.Archive.ArchivablesListForReading;
            foreach (IArchivable a in list.ToList())
                if (!kept.Contains(a)) Find.Archive.Remove(a);
            list.Clear();
            list.AddRange(before);
        }

        private static int MessageCount() => ((IList)messagesField.GetValue(null)).Count;

        private static (object seed, object iterations) RandState() => (randSeed.GetValue(null), randIterations.GetValue(null));

        private static Dialog_MessageBox LastDialog() => Find.WindowStack.Windows.OfType<Dialog_MessageBox>().LastOrDefault();

        private static void Confirm(Dialog_MessageBox d)
        {
            if (d == null) return;
            d.buttonAAction?.Invoke();
            Find.WindowStack.TryRemove(d, doCloseSound: false);
        }

        /// <summary>The menu option for the commodity, its action run and the confirmation it opened returned (null when there is
        /// none).</summary>
        private static Dialog_MessageBox OpenDialog(Figure f, Fix t, CommodityDef c, out PurchaseQuote q, out FloatMenuOption option)
        {
            q = PurchaseOrders.Quote(t.life, c, t.Tech);
            string label = q.Ok ? "LW_Purchase_Option".Translate(q.count.Named("COUNT"), q.thing.label.Named("THING"), q.price.Named("SILVER")).Resolve() : null;
            option = label == null ? null : PurchaseOrders.MenuOptions(f, map).FirstOrDefault(o => o.Label == label);
            if (option == null || option.Disabled) return null;
            int dialogs = Find.WindowStack.Windows.OfType<Dialog_MessageBox>().Count();
            option.action();
            return Find.WindowStack.Windows.OfType<Dialog_MessageBox>().Count() > dialogs ? LastDialog() : null;
        }

        /// <summary>The visit: the merchant (back in the world, then on the map) is swapped in, which tells their order.</summary>
        private static ChoiceLetter_Purchase Visit(Figure f, Fix t, PurchaseOrder o)
        {
            Leave(f);
            OnMap(f);
            PurchaseOrders.Notify_MerchantOnMap(f, t.Town, map);
            List<ChoiceLetter_Purchase> letters = PurchaseLetters(o.id);
            return letters.Count == 1 ? letters[0] : null;
        }

        private static void Reached() => reached = true;

        /// <summary>A required subcase got as far as its assertions.</summary>
        private static void Ran(string sub) => ran.Add(sub);

        /// <summary>A skip the spec names ("O9b: no site"): it covers the subcase it opens with and the ones whose names continue
        /// it.</summary>
        private static void Skip(string why)
        {
            reached = true;
            skipped.Add(why.Split(':')[0]);
            Log.Message($"[LivingWorld:test] purchases: SKIP {why}");
        }

        /// <summary>One case: an empty order list, everything it touched put back; it counts when it reached its checks and every subcase
        /// in <paramref name="subcases"/> ran or took a named skip.</summary>
        private static void Case(string name, Action body, params string[] subcases)
        {
            List<PurchaseOrder> savedOrders = Comp.purchaseOrders;
            Comp.purchaseOrders = new List<PurchaseOrder>();
            LivingWorldSettings stored = LivingWorldMod.Stored;
            (bool purchasesWas, bool figuresWas) = (stored.purchaseOrders, stored.figures);
            var lettersBefore = new HashSet<Letter>(Find.LetterStack.LettersListForReading);
            var thingsBefore = new HashSet<Thing>(Delivered());
            var windowsBefore = new HashSet<Window>(Find.WindowStack.Windows);
            var messagesBefore = ((IList)messagesField.GetValue(null)).Cast<object>().ToList();
            List<IArchivable> archiveBefore = Find.Archive.ArchivablesListForReading.ToList();
            reached = false;
            bool threw = false;
            ran.Clear();
            skipped.Clear();
            try
            {
                body();
            }
            catch (Exception e)
            {
                threw = true;
                problems.Add($"purchases: {name}: threw {e.GetType().Name}: {e.Message} ({e.StackTrace?.Split('\n').FirstOrDefault()?.Trim()})");
            }
            finally
            {
                Cleanup(lettersBefore, thingsBefore, windowsBefore, messagesBefore, archiveBefore);
                stored.purchaseOrders = purchasesWas;
                stored.figures = figuresWas;
                Comp.purchaseOrders = savedOrders;
            }
            if (!reached)
            {
                problems.Add($"purchases: {name}: did not reach its checks");
                return;
            }
            // A throw is the case's failure already; otherwise a subcase that neither ran nor took a named skip is a failure, not a pass.
            string[] missing = threw ? new string[0] : subcases.Where(sub => !ran.Contains(sub) && !skipped.Any(p => sub.StartsWith(p, StringComparison.Ordinal))).ToArray();
            foreach (string sub in missing) problems.Add($"purchases: {name}: subcase {sub} did not reach its checks");
            if (missing.Length == 0) casesDone++;
        }

        private static void Cleanup(HashSet<Letter> lettersBefore, HashSet<Thing> thingsBefore, HashSet<Window> windowsBefore, List<object> messagesBefore, List<IArchivable> archiveBefore)
        {
            PurchaseOrders.TestNoRoom = false;
            foreach (Window w in Find.WindowStack.Windows.Where(w => !windowsBefore.Contains(w)).ToList()) Find.WindowStack.TryRemove(w, doCloseSound: false);
            foreach (Pawn p in placedPawns)
                if (p.Spawned) p.DeSpawn();
            foreach (Pawn p in placedPawns)
                if (!p.Dead && !p.Discarded && !Find.WorldPawns.Contains(p) && !p.Spawned) Find.WorldPawns.PassToWorld(p);
            placedPawns.Clear();
            foreach (Figure f in made) Comp.figures.Remove(f);
            made.Clear();
            Figures.ResetCache();
            foreach (KeyValuePair<int, int?> p in preferredWas)
            {
                if (p.Value is int source) Bridge.PreferredTradeSource[p.Key] = source;
                else Bridge.PreferredTradeSource.Remove(p.Key);
            }
            preferredWas.Clear();
            foreach (Thing t in Delivered().Where(t => !thingsBefore.Contains(t)).ToList()) t.Destroy();
            foreach (Letter l in Find.LetterStack.LettersListForReading.Where(l => !lettersBefore.Contains(l)).ToList()) Find.LetterStack.RemoveLetter(l);
            RestoreArchive(archiveBefore);
            RestoreMessages(messagesBefore);
            for (int i = undo.Count - 1; i >= 0; i--)
            {
                try
                {
                    undo[i]();
                }
                catch (Exception e)
                {
                    problems.Add($"purchases: cleanup threw {e.GetType().Name}: {e.Message}");
                }
            }
            undo.Clear();
            usedTowns.Clear();
            relaxed.Clear();
            snapped.Clear();
        }


        private static bool Prepared()
        {
            Comp.RebuildIndexes(seedMissing: true);
            map = Neighbourhood.Home;
            textiles = DefDatabase<CommodityDef>.GetNamedSilentFail("LW_Textiles");
            components = DefDatabase<CommodityDef>.GetNamedSilentFail("LW_Components");
            medicine = DefDatabase<CommodityDef>.GetNamedSilentFail("LW_Medicine");
            deliverable = new List<ThingDef> { ThingDefOf.ComponentIndustrial, ThingDefOf.Cloth, ThingDefOf.MedicineHerbal, ThingDefOf.MedicineIndustrial };
            return map != null && LivingWorldMod.Settings.figures && textiles != null && components != null && medicine != null;
        }

        private static void Run()
        {
            casesDone = 0;
            if (!Prepared())
            {
                Log.Message("[LivingWorld:test] purchases: no colony map, figures or commodities (skipped)");
                return;
            }
            bool purchases = LivingWorldMod.Stored.purchaseOrders, economy = LivingWorldMod.Stored.simulateEconomy;
            settingWas = purchases;
            LivingWorldMod.Stored.purchaseOrders = true;
            if (!economy || !PurchaseOrders.Active)
            {
                problems.Add($"purchases: fixture: orders are not active in this run (setting {purchases}, economy {economy})");
                LivingWorldMod.Stored.purchaseOrders = purchases;
                return;
            }
            Case("O1", Quote);
            Case("O2", Gizmo, "O2c", "O2d");
            Case("O3", PlaceThroughMenu);
            Case("O4", StaleConfirmation);
            Case("O5", Delivery);
            Case("O6", CannotPayGoneOff);
            Case("O7", DeclineOnce);
            Case("O8", MerchantFate, "O8a", "O8b", "O8c", "O8d", "O8e", "O8f", "O8g");
            Case("O9", Validation, "O9a", "O9a2", "O9b", "O9c", "O9d", "O9e", "O9f", "O9f2", "O9g", "O9h");
            Case("O10", Routing, "O10c");
            Case("O11", RealArrival, "O11b");
            Case("O13", OffAndRemoval, "O13a", "O13b");
            Case("O14", Legibility);
            Case("O15", VanillaArrival, "O15a", "O15b");
            AcrossSaveSetup();
            Log.Message($"[LivingWorld:test] purchases: cases={casesDone}/{CasesTotal}, {problems.Count} problems");
        }


        private static string Text(string key, params NamedArgument[] args) => key.Translate(args).Resolve();

        private static void Quote()
        {
            Fix t = PickTown(components);
            if (t == null)
            {
                Fixture("O1", "no town whose people can make components");
                return;
            }
            Reached();
            CompSettlementLife life = t.life;
            string home = t.Town.Label;
            life.stock[components.index] = 1e6f;
            PurchaseQuote q = PurchaseOrders.Quote(life, components, TechLevel.Industrial);
            Expect(q.Ok && q.thing == ThingDefOf.ComponentIndustrial && q.count == 5, $"O1a: components at Industrial: {(q.Ok ? $"{q.count} {q.thing?.defName}" : q.refusal)}");
            float units = Handover.Units(ThingDefOf.ComponentIndustrial, 5, out _);
            Expect(Near(q.units, units) && units > 0f, $"O1a: units {q.units} of {units}");
            float mv = ThingDefOf.ComponentIndustrial.GetStatValueAbstract(StatDefOf.MarketValue);
            float factor = MarketTrade.PlayerFactorAt(life, components, true);
            int price = Mathf.Max(5, Mathf.RoundToInt(5 * mv * 1.4f * (1f + Find.Storyteller.difficulty.tradePriceFactorLoss) * factor * 1.25f / 5f) * 5);
            Expect(q.price == price, $"O1a: price {q.price} of {price}");
            Thing made = ThingMaker.MakeThing(ThingDefOf.ComponentIndustrial);
            float v = TradeUtility.GetPricePlayerBuy(made, 1f, 1f, 0f, 0f);
            made.Destroy();
            float low = 1.25f * 5 * v * factor;
            Expect(Mathf.Abs(q.price - low) <= 2.51f && q.price % 5 == 0, $"O1a: price {q.price} is not the nearest 5 to {low:F2}, a Normal trader's price with the premium");
            Expect(ThingDefOf.ComponentIndustrial.techLevel == TechLevel.Undefined, $"O1b: ComponentIndustrial has tech level {ThingDefOf.ComponentIndustrial.techLevel} (the spec's premise: none)");
            PurchaseQuote neolithic = PurchaseOrders.Quote(life, components, TechLevel.Neolithic);
            string cannot = Text("LW_Purchase_CannotMake", components.label.Named("THING"), home.Named("HOME"));
            Expect(!neolithic.Ok && neolithic.refusal == cannot, $"O1b: components at Neolithic: {(neolithic.Ok ? "orderable" : neolithic.refusal)}");
            PurchaseQuote medieval = PurchaseOrders.Quote(life, components, TechLevel.Medieval);
            Expect(medieval.Ok && medieval.thing == ThingDefOf.ComponentIndustrial && medieval.count == 5, $"O1b: components at Medieval: {(medieval.Ok ? $"{medieval.count} {medieval.thing?.defName}" : medieval.refusal)}");
            life.stock[medicine.index] = 1e6f;
            life.stock[textiles.index] = 1e6f;
            PurchaseQuote herbal = PurchaseOrders.Quote(life, medicine, TechLevel.Medieval), industrial = PurchaseOrders.Quote(life, medicine, TechLevel.Industrial), cloth = PurchaseOrders.Quote(life, textiles, TechLevel.Neolithic);
            Expect(herbal.Ok && herbal.thing == ThingDefOf.MedicineHerbal && herbal.count == 10, $"O1c: medicine at Medieval: {(herbal.Ok ? $"{herbal.count} {herbal.thing?.defName}" : herbal.refusal)}");
            Expect(industrial.Ok && industrial.thing == ThingDefOf.MedicineIndustrial && industrial.count == 6, $"O1c: medicine at Industrial: {(industrial.Ok ? $"{industrial.count} {industrial.thing?.defName}" : industrial.refusal)}");
            Expect(cloth.Ok && cloth.thing == ThingDefOf.Cloth && cloth.count == 40, $"O1c: textiles at Neolithic: {(cloth.Ok ? $"{cloth.count} {cloth.thing?.defName}" : cloth.refusal)}");
            float reserve = Reserve * life.TargetStock(components);
            life.stock[components.index] = reserve + units - 0.01f;
            PurchaseQuote short1 = PurchaseOrders.Quote(life, components, TechLevel.Industrial);
            Expect(!short1.Ok && short1.refusal == Text("LW_Purchase_NoSurplus", ThingDefOf.ComponentIndustrial.label.Named("THING"), home.Named("HOME")), $"O1d: a hundredth short of the reserve: {(short1.Ok ? "orderable" : short1.refusal)}");
            life.stock[components.index] = reserve + units + 0.01f;
            Expect(PurchaseOrders.Quote(life, components, TechLevel.Industrial).Ok, "O1d: a hundredth over the reserve is not orderable");
            Figure f = Merchant("O1", t);
            if (f != null)
            {
                float[] stock = (float[])life.stock.Clone();
                float fame = life.fame;
                int states = Comp.factionStates.Count;
                (object seed, object iterations) rand = RandState();
                PurchaseOrders.Quote(life, components, TechLevel.Industrial);
                PurchaseOrders.Quote(life, medicine, TechLevel.Medieval);
                PurchaseOrders.MenuOptions(f, map);
                Expect(life.stock.SequenceEqual(stock) && life.fame == fame && Comp.factionStates.Count == states, "O1e: quoting or the menu changed stock, fame or the factions' states");
                Expect(RandState().Equals(rand), "O1e: quoting or the menu drew a random number");
            }
            float[] consumption = life.consumptionPerCapita;
            life.consumptionPerCapita = null;
            life.stock[components.index] = 1e6f;
            PurchaseQuote notReady = PurchaseOrders.Quote(life, components, TechLevel.Industrial);
            life.consumptionPerCapita = consumption;
            Expect(!notReady.Ok && notReady.refusal == Text("LW_Purchase_NotReady", home.Named("HOME")), $"O1f: with no consumption profile: {(notReady.Ok ? "orderable" : notReady.refusal)}");
        }


        /// <summary>The order in the menu of each orders command among the merchant's gizmos.</summary>
        private static List<Command_Action> OrderCommands(Pawn p) => OrderCommands(p, p.GetGizmos());

        private static List<Command_Action> OrderCommands(Pawn p, IEnumerable<Gizmo> gizmos)
        {
            var found = new List<Command_Action>();
            foreach (MerchantOrders.OrdersCommand orders in gizmos.OfType<MerchantOrders.OrdersCommand>())
            {
                orders.action();
                FloatMenu menu = Find.WindowStack.FloatMenu;
                Find.WindowStack.TryRemove(menu, doCloseSound: false);
                var lines = (List<FloatMenuOption>)AccessTools.Field(typeof(FloatMenu), "options").GetValue(menu);
                foreach (Command_Action order in PurchaseOrders.Gizmos(p).OfType<Command_Action>())
                {
                    string label = order.Disabled ? Text("LW_Orders_NotNow", order.defaultLabel.Named("ACTION"), order.disabledReason.Named("REASON")) : order.defaultLabel;
                    if (lines.Count(o => o.Label == label && o.Disabled == order.Disabled) == 1) found.Add(order);
                }
            }
            return found;
        }

        private static void Gizmo()
        {
            Fix t = PickTown(textiles);
            Figure m = t == null ? null : Merchant("O2", t);
            if (m == null)
            {
                Fixture("O2", "no town and merchant");
                return;
            }
            Reached();
            OnMap(m);
            IEnumerable<Gizmo> replay = m.pawn.GetGizmos();
            Patch_Pawn_GetGizmos_Orders.Postfix(m.pawn, ref replay);
            for (int i = 0; i < 2; i++)
            {
                List<Command_Action> usable = OrderCommands(m.pawn, replay);
                Expect(usable.Count == 1 && !usable[0].Disabled && usable[0].action != null, "O2a: replay must yield one usable order command");
            }
            List<Command_Action> cmds = OrderCommands(m.pawn);
            Expect(cmds.Count == 1 && !cmds[0].Disabled, $"O2a: {cmds.Count} order commands on a merchant on the map ({(cmds.Count == 1 ? cmds[0].disabledReason : "")})");
            Expect(cmds.Count == 1 && !cmds[0].groupable, "O2a: the command can be grouped");
            Pawn colonist = map.mapPawns.FreeColonistsSpawned.FirstOrDefault();
            Expect(colonist != null && OrderCommands(colonist).Count == 0, "O2b: a free colonist has an order command");
            Pawn stranger = TestPeople.New(t.Faction.RandomPawnKind(), t.Faction);
            GenSpawn.Spawn(stranger, CellFinder.RandomClosewalkCellNear(map.Center, map, 8), map);
            try
            {
                Expect(OrderCommands(stranger).Count == 0, "O2b: a pawn of the faction that is no figure has an order command");
            }
            finally
            {
                if (!stranger.Destroyed) stranger.Destroy();
            }
            LivingWorldMod.Stored.purchaseOrders = false;
            Expect(OrderCommands(m.pawn).Count == 0, "O2b: the order command is shown with the setting off");
            Expect(PurchaseOrders.MenuOptions(m, map).Count == 0, "O2b: the menu has options with the setting off");
            LivingWorldMod.Stored.purchaseOrders = true;
            LivingWorldMod.Stored.figures = false;
            Expect(OrderCommands(m.pawn).Count == 0, "O2b: the order command is shown with the figures setting off");
            Expect(PurchaseOrders.MenuOptions(m, map).Count == 0, "O2b: the menu has options with the figures setting off");
            LivingWorldMod.Stored.figures = true;
            PurchaseOrder o = Placed("O2", t, m, textiles);
            if (o != null)
            {
                Ran("O2c");
                cmds = OrderCommands(m.pawn);
                Expect(cmds.Count == 1 && cmds[0].Disabled && cmds[0].disabledReason != null && cmds[0].disabledReason.Contains(o.thing.label), $"O2c: with an order open the command is {(cmds.Count == 1 ? (cmds[0].Disabled ? "disabled: " + cmds[0].disabledReason : "enabled") : "missing")}");
            }
            var others = new List<Figure>();
            for (int i = 0; i < MaxOpen - 1 && o != null; i++)
            {
                Fix u = PickTown(textiles);
                if (u == null) break;
                Figure g = Merchant("O2d", u);
                if (g == null) break;
                OnMap(g);
                Surplus(u, textiles);
                PurchaseOrder p = PurchaseOrders.Place(g.id, textiles, PurchaseOrders.Quote(u.life, textiles, u.Tech).price, map);
                if (p == null)
                {
                    Fixture("O2d", $"no order for the extra merchant of {u.Town.Label}");
                    break;
                }
                others.Add(g);
            }
            if (others.Count < MaxOpen - 1 || o == null)
            {
                Skip("O2d: four towns");
                return;
            }
            Fix w = PickTown(textiles);
            Figure fourth = w == null ? null : Merchant("O2d", w);
            if (fourth == null)
            {
                if (w == null) Skip("O2d: four towns");
                return;
            }
            Ran("O2d");
            OnMap(fourth);
            cmds = OrderCommands(fourth.pawn);
            Expect(cmds.Count == 1 && cmds[0].Disabled && cmds[0].disabledReason == "LW_Purchase_TooMany".Translate(MaxOpen).Resolve(),
                $"O2d: a fourth merchant's command is {(cmds.Count == 1 ? (cmds[0].Disabled ? "disabled: " + cmds[0].disabledReason : "enabled") : "missing")} with {Comp.purchaseOrders.Count} orders open");
        }


        private static void PlaceThroughMenu()
        {
            Fix t = PickTown(components);
            Figure m = t == null ? null : Merchant("O3", t);
            if (m == null)
            {
                Fixture("O3", "no town and merchant");
                return;
            }
            Reached();
            OnMap(m);
            Surplus(t, components);
            PurchaseQuote q = PurchaseOrders.Quote(t.life, components, t.Tech);
            Silver(map, q.price + 50);
            float stock = Stock(t, components), recent = t.life.recentTrade, treasury = t.fs.treasury;
            float[] imports = t.life.importsDaily;
            float[] importsCopy = (float[])imports?.Clone();
            int silver = Demands.ColonySilver(map), now = Now;
            Dialog_MessageBox d = OpenDialog(m, t, components, out q, out FloatMenuOption option);
            Expect(option != null && d != null, $"O3: the menu offered {(option == null ? "no enabled option" : "an option but no confirmation")} for components at {q.price} silver");
            if (d == null) return;
            string confirmation = d.text.Resolve().StripTags(); // the game colours "60 days"
            Expect(confirmation.Contains("Order: ") && confirmation.Contains("\nPayment") && confirmation.Contains("\nDue")
                && confirmation.Contains("\nFill") && confirmation.Contains("\nIf not") && confirmation.Contains($"Lasts up to {OrderDays} days.")
                && confirmation.Contains($"You pay {q.price} silver, fixed.") && confirmation.Contains("full sum ready at the colony") && confirmation.Contains("Going back costs nothing"),
                $"O3: the placement confirmation must end with the five terms lines and the order duration: {confirmation}");
            Confirm(d);
            Expect(Comp.purchaseOrders.Count == 1, $"O3: {Comp.purchaseOrders.Count} orders after confirming");
            PurchaseOrder o = Comp.purchaseOrders.FirstOrDefault();
            if (o == null) return;
            Expect(Near(Stock(t, components), stock - q.units, 1e-4f), $"O3: the town's stock moved by {Stock(t, components) - stock} of -{q.units}");
            Expect(ReferenceEquals(t.life.importsDaily, imports) && (imports == null || imports.SequenceEqual(importsCopy)), "O3: the reservation was written to the import flow");
            Expect(t.life.recentTrade == recent && t.fs.treasury == treasury && Demands.ColonySilver(map) == silver, "O3: placing moved recent trade, the treasury or the colony's silver");
            Expect(o.figureId == m.id && o.townId == t.Town.ID && o.ownerFactionId == t.Faction.loadID && o.thing == q.thing && o.count == q.count && Near(o.units, q.units, 1e-4f) && o.price == q.price && o.commodity == components,
                $"O3: the record holds figure {o.figureId}/{m.id}, town {o.townId}/{t.Town.ID}, owner {o.ownerFactionId}/{t.Faction.loadID}, {o.count} {o.thing?.defName}, price {o.price}/{q.price}");
            Expect(o.expiresTick == now + OrderDays * GenDate.TicksPerDay && o.placedTick == now && o.id > 0, $"O3: the record expires at {o.expiresTick - now} ticks (wanted {OrderDays * GenDate.TicksPerDay}), id {o.id}");
        }

        private static void StaleConfirmation()
        {
            Fix t = PickTown(components);
            Figure m = t == null ? null : Merchant("O4", t);
            if (m == null)
            {
                Fixture("O4", "no town and merchant");
                return;
            }
            Reached();
            OnMap(m);
            Surplus(t, components);
            Dialog_MessageBox d = OpenDialog(m, t, components, out PurchaseQuote q, out _);
            if (d == null)
            {
                Fixture("O4a", "no confirmation dialog");
                return;
            }
            t.life.stock[components.index] = Reserve * t.life.TargetStock(components);
            float stock = Stock(t, components);
            ClearMessages();
            Confirm(d);
            Expect(Comp.purchaseOrders.Count == 0 && Stock(t, components) == stock && MessageCount() == 1, $"O4a: a confirmation at the reserve left {Comp.purchaseOrders.Count} orders, stock {Stock(t, components) - stock:+0.####;-0.####;0}, {MessageCount()} messages");
            Surplus(t, components);
            t.life.fame = 0f;
            d = OpenDialog(m, t, components, out q, out _);
            if (d == null)
            {
                Fixture("O4b", "no confirmation dialog");
                return;
            }
            t.life.fame = 0.9f;
            if (PurchaseOrders.Quote(t.life, components, t.Tech).price == q.price) t.life.fame = -0.9f;
            if (!PurchaseOrders.Quote(t.life, components, t.Tech).Ok || PurchaseOrders.Quote(t.life, components, t.Tech).price == q.price) Fixture("O4b", "fame does not move the price");
            stock = Stock(t, components);
            ClearMessages();
            Confirm(d);
            Expect(Comp.purchaseOrders.Count == 0 && Stock(t, components) == stock && MessageCount() == 1, $"O4b: a confirmation at another price left {Comp.purchaseOrders.Count} orders, stock {Stock(t, components) - stock:+0.####;-0.####;0}, {MessageCount()} messages");
            t.life.fame = 0f;
            foreach (string how in new[] { "prisoner", "recruited", "retired" })
            {
                Fix u = PickTown(components);
                Figure g = u == null ? null : Merchant(u);
                if (g == null)
                {
                    Fixture("O4c", $"no merchant for '{how}'");
                    continue;
                }
                t = u;
                OnMap(g);
                Surplus(t, components);
                d = OpenDialog(g, t, components, out q, out _);
                if (d == null)
                {
                    Fixture("O4c", $"no confirmation dialog ({how})");
                    continue;
                }
                if (how == "prisoner") g.pawn.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Prisoner);
                else if (how == "recruited") g.pawn.SetFaction(Faction.OfPlayer);
                else if (Careers.Retire(Comp, g) is Figure heir) made.Add(heir);
                else
                {
                    Fixture("O4c", "the merchant could not retire");
                    continue;
                }
                stock = Stock(t, components);
                ClearMessages();
                Confirm(d);
                Expect(Comp.purchaseOrders.Count == 0 && Stock(t, components) == stock && MessageCount() == 1, $"O4c: a confirmation for a merchant who is {how} left {Comp.purchaseOrders.Count} orders, stock {Stock(t, components) - stock:+0.####;-0.####;0}, {MessageCount()} messages");
                if (how == "prisoner") g.pawn.guest.SetGuestStatus(null);
                else if (how == "recruited") g.pawn.SetFaction(t.Faction);
                Comp.purchaseOrders.Clear();
            }
        }


        private static void Delivery()
        {
            Fix t = PickTown(components);
            Figure m = t == null ? null : Merchant("O5", t);
            if (m == null)
            {
                Fixture("O5", "no town and merchant");
                return;
            }
            Reached();
            PurchaseOrder o = Placed("O5", t, m, components);
            if (o == null) return;
            (int id, int price, int count, float units, ThingDef def) = (o.id, o.price, o.count, o.units, o.thing);
            float afterPlacing = Stock(t, components);
            t.life.fame = 0.3f;
            ChoiceLetter_Purchase letter = Visit(m, t, o);
            Expect(letter != null && letter.orderId == id, $"O5: {PurchaseLetters(id).Count} letters for the order after the visit");
            if (letter == null) return;
            Expect(letter.Choices.Count() == 3 && Traverse.Create(letter.Choices.First()).Field("text").GetValue<string>() == "LW_Purchase_Pay".Translate(price).Resolve(), "O5: the delivery letter's choices are not Pay, Reject, Postpone");
            string deliveryText = letter.Text.Resolve();
            Expect(deliveryText.Contains("up to 5 points") && deliveryText.Contains("Another visit is not certain"), "O5: the letter omits the cost of rejection or promises another visit");
            Expect(deliveryText.Contains("Order: ") && deliveryText.Contains("\nPayment") && deliveryText.Contains("\nDue")
                && deliveryText.Contains("\nFill") && deliveryText.Contains("\nIf not"), "O5: the purchase delivery letter must end with the five terms lines");
            Silver(map, price + 7);
            float recent = t.life.recentTrade, traded = m.tradedSilver, treasury = t.fs.treasury;
            int entries = Comp.chronicle.entries.Count(e => e.defName == "LW_PurchaseDelivered");
            List<Thing> before = ThingsOf(def);
            int carried = m.pawn.inventory?.innerContainer.TotalStackCountOfDef(def) ?? 0;
            DiplomacyChecks.BlockSilverSplit(() =>
                Expect(!PurchaseOrders.Accept(letter), "O5: a blocked payment was accepted"));
            Expect(PurchaseOrders.ById(id) == o && PurchaseLetters(id).Contains(letter) && o.price == price
                && Demands.ColonySilver(map) == price + 7 && !ThingsOf(def).Except(before).Any()
                && t.fs.treasury == treasury && t.life.recentTrade == recent && m.tradedSilver == traded
                && Comp.chronicle.entries.Count(e => e.defName == "LW_PurchaseDelivered") == entries,
                "O5: a blocked payment closed the order, left goods or recorded a delivery");
            bool ok = PurchaseOrders.Accept(letter);
            Expect(ok, "O5: Pay was refused with the silver and the merchant here");
            Expect(Demands.ColonySilver(map) == 7, $"O5: the colony has {Demands.ColonySilver(map)} silver after paying {price} of {price + 7}");
            List<Thing> after = ThingsOf(def).Except(before).ToList();
            Expect(after.Count == 1 && after[0].stackCount == count && (after[0].TryGetComp<CompQuality>()?.Quality ?? QualityCategory.Normal) == QualityCategory.Normal,
                $"O5: {after.Count} new stacks of {def.defName} ({string.Join(",", after.Select(x => x.stackCount))}), wanted one of {count}");
            Expect((m.pawn.inventory?.innerContainer.TotalStackCountOfDef(def) ?? 0) == carried, "O5: the goods went through the merchant's inventory");
            Expect(Near(t.fs.treasury, treasury + price, 1e-2f), $"O5: the faction's treasury rose by {t.fs.treasury - treasury} of {price}");
            Expect(Near(Stock(t, components), afterPlacing, 1e-4f), $"O5: delivery moved the town's stock by {Stock(t, components) - afterPlacing}");
            Expect(Near(t.life.recentTrade, recent + units, 1e-3f), $"O5: recent trade rose by {t.life.recentTrade - recent} of {units}");
            Expect(Near(m.tradedSilver, traded + price, 1e-2f), $"O5: the merchant's traded silver rose by {m.tradedSilver - traded} of {price}");
            Expect(PurchaseOrders.ById(id) == null && PurchaseLetters(id).Count == 0, "O5: the order or its letter is still there after delivery");
            List<ChronicleEntry> delivered = Comp.chronicle.entries.Where(e => e.defName == "LW_PurchaseDelivered").ToList();
            Expect(delivered.Count == entries + 1 && delivered.Last().text.Contains(t.Town.Label), $"O5: {delivered.Count - entries} new delivered entries, the last '{delivered.LastOrDefault()?.text}'");
            Expect(PurchaseOrders.StatDelivered >= 1, "O5: the delivery was not counted");
            int silver = Demands.ColonySilver(map);
            Expect(PurchaseOrders.Accept(letter), "O5b: the answered letter was not accepted a second time");
            Expect(Demands.ColonySilver(map) == silver && ThingsOf(def).Except(before).Count() == 1 && Near(Stock(t, components), afterPlacing, 1e-4f) && Near(t.fs.treasury, treasury + price, 1e-2f), "O5b: the second answer moved goods, silver, stock or the treasury");
            Surplus(t, components);
            PurchaseQuote q = PurchaseOrders.Quote(t.life, components, t.Tech);
            PurchaseOrder o2 = q.Ok ? PurchaseOrders.Place(m.id, components, q.price, map) : null;
            ChoiceLetter_Purchase letter2 = o2 == null ? null : Visit(m, t, o2);
            if (letter2 == null)
            {
                Fixture("O5c", "no second order or letter");
                return;
            }
            Silver(map, o2.price + 7);
            (silver, treasury, recent, traded) = (Demands.ColonySilver(map), t.fs.treasury, t.life.recentTrade, m.tradedSilver);
            int stacks = ThingsOf(def).Count;
            PurchaseOrders.TestNoRoom = true;
            bool paid = PurchaseOrders.Accept(letter2);
            PurchaseOrders.TestNoRoom = false;
            Expect(!paid, "O5c: Pay with no room was accepted");
            Expect(Demands.ColonySilver(map) == silver && t.fs.treasury == treasury && t.life.recentTrade == recent && m.tradedSilver == traded && ThingsOf(def).Count == stacks,
                $"O5c: with no room silver {Demands.ColonySilver(map) - silver:+0;-0;0}, treasury {t.fs.treasury - treasury:+0.##;-0.##;0}, recent trade {t.life.recentTrade - recent:+0.##;-0.##;0}, traded {m.tradedSilver - traded:+0.##;-0.##;0}, stacks {ThingsOf(def).Count - stacks:+0;-0;0}");
            Expect(PurchaseOrders.ById(o2.id) != null && Find.LetterStack.LettersListForReading.Contains(letter2), "O5c: with no room the order or the letter was lost");
            Expect(PurchaseOrders.Accept(letter2) && Demands.ColonySilver(map) == 7, "O5c: with room the order was not paid");
        }

        private static void CannotPayGoneOff()
        {
            Fix t = PickTown(components);
            Figure m = t == null ? null : Merchant("O6", t);
            if (m == null)
            {
                Fixture("O6", "no town and merchant");
                return;
            }
            Reached();
            float before = 0f;
            PurchaseOrder Open(out ChoiceLetter_Purchase letter)
            {
                Surplus(t, components);
                before = Stock(t, components);
                PurchaseOrder o = Placed("O6", t, m, components);
                letter = o == null ? null : Visit(m, t, o);
                if (letter == null) Fixture("O6", "no order or letter");
                return letter == null ? null : o;
            }
            PurchaseOrder a = Open(out ChoiceLetter_Purchase la);
            if (a == null) return;
            Silver(map, a.price - 1);
            float treasury = t.fs.treasury, stock = Stock(t, components);
            int stacks = ThingsOf(a.thing).Count;
            Expect(!PurchaseOrders.Accept(la), "O6a: the order was paid with one silver short");
            Expect(Demands.ColonySilver(map) == a.price - 1 && t.fs.treasury == treasury && Stock(t, components) == stock && ThingsOf(a.thing).Count == stacks && PurchaseOrders.ById(a.id) != null, "O6a: the refused payment moved something or lost the order");
            Silver(map, a.price + 7);
            Leave(m);
            Expect(PurchaseOrders.Accept(la), "O6b: a letter for a merchant who left was kept");
            Expect(Demands.ColonySilver(map) == a.price + 7 && ThingsOf(a.thing).Count == stacks && PurchaseOrders.ById(a.id) != null && t.fs.treasury == treasury, "O6b: the answer with the merchant gone moved something or ended the order");
            OnMap(m);
            float fame = t.life.fame;
            LivingWorldMod.Stored.purchaseOrders = false;
            Expect(PurchaseOrders.Accept(la) && Demands.ColonySilver(map) == a.price + 7 && PurchaseOrders.ById(a.id) != null, "O6c: the answer with the setting off moved something");
            PurchaseOrders.Decline(la);
            Expect(t.life.fame == fame && PurchaseOrders.ById(a.id) != null && Stock(t, components) == stock, "O6c: Reject with the setting off changed the town's view of the colony or the order");
            PurchaseOrders.DailyCheck(Comp);
            Expect(PurchaseOrders.ById(a.id) == null && Near(Stock(t, components), before, 1e-4f), $"O6c: the daily check with the setting off left the order {(PurchaseOrders.ById(a.id) == null ? "ended" : "open")}, stock {Stock(t, components) - before:+0.####;-0.####;0} from the start");
        }

        private static void DeclineOnce()
        {
            Fix t = PickTown(components);
            Figure m = t == null ? null : Merchant("O7", t);
            if (m == null)
            {
                Fixture("O7", "no town and merchant");
                return;
            }
            Reached();
            PurchaseOrder a = Placed("O7", t, m, components);
            if (a == null) return;
            t.life.fame = 0f;
            float afterPlacing = Stock(t, components);
            ChoiceLetter_Purchase la = Visit(m, t, a);
            if (la == null)
            {
                Fixture("O7", "no letter");
                return;
            }
            (int idA, float units) = (a.id, a.units);
            PurchaseOrders.Decline(la);
            Expect(Near(Stock(t, components), afterPlacing + units, 1e-4f), $"O7a: Reject returned {Stock(t, components) - afterPlacing} of {units}");
            Expect(Near(t.life.fame, -0.05f, 1e-4f), $"O7a: the town's view of the colony is {t.life.fame} after 0 (-0.05)");
            Expect(PurchaseOrders.ById(idA) == null && PurchaseLetters(idA).Count == 0, "O7a: the order or its letter is left after Reject");
            float stock = Stock(t, components), fame = t.life.fame;
            PurchaseOrders.End(a, PurchaseEnd.Declined);
            PurchaseOrders.Decline(la);
            Expect(Stock(t, components) == stock && t.life.fame == fame, $"O7a: ending or declining again moved stock {Stock(t, components) - stock:+0.####;-0.####;0} or fame {t.life.fame - fame:+0.####;-0.####;0}");
            Surplus(t, components);
            PurchaseQuote q = PurchaseOrders.Quote(t.life, components, t.Tech);
            PurchaseOrder b = q.Ok ? PurchaseOrders.Place(m.id, components, q.price, map) : null;
            if (b == null)
            {
                Fixture("O7b", "no second order");
                return;
            }
            Silver(map, b.price + 7);
            (stock, fame) = (Stock(t, components), t.life.fame);
            float treasury = t.fs.treasury;
            int stacks = ThingsOf(b.thing).Count;
            Expect(PurchaseOrders.Accept(la), "O7b: the old letter's Pay was not simply dropped");
            PurchaseOrders.Decline(la);
            Expect(Demands.ColonySilver(map) == b.price + 7 && Stock(t, components) == stock && t.life.fame == fame && t.fs.treasury == treasury && ThingsOf(b.thing).Count == stacks && PurchaseOrders.ById(b.id) != null,
                $"O7b: the old letter touched the newer order (silver {Demands.ColonySilver(map) - b.price - 7:+0;-0;0}, fame {t.life.fame - fame:+0.##;-0.##;0}, open {PurchaseOrders.ById(b.id) != null})");
        }


        /// <summary>A fresh merchant with an order (back in the world unless <paramref name="spawned"/>): the town, the merchant, the order
        /// and the stock before placing.</summary>
        private static bool Fresh(string c, bool spawned, out Fix t, out Figure m, out PurchaseOrder o, out float before, CommodityDef commodity = null)
        {
            commodity ??= textiles;
            t = PickTown(commodity);
            (m, o, before) = (null, null, 0f);
            if (t == null)
            {
                Fixture(c, $"no further town (without a merchant yet) whose people can make {commodity.defName}");
                return false;
            }
            m = Merchant(c, t);
            if (m == null) return false;
            Surplus(t, commodity);
            before = Stock(t, commodity);
            o = Placed(c, t, m, commodity);
            if (o != null && !spawned) Leave(m);
            return o != null;
        }

        private static void MerchantFate()
        {
            if (!Fresh("O8", false, out Fix t, out Figure m, out PurchaseOrder o, out float before)) return;
            Reached();
            Ran("O8a");
            m.pawn.Kill(null);
            Expect(PurchaseOrders.ById(o.id) == null && Near(Stock(t, textiles), before, 1e-4f), $"O8a: after the merchant's death the order is {(PurchaseOrders.ById(o.id) == null ? "ended" : "open")}, stock {Stock(t, textiles) - before:+0.####;-0.####;0} from the start");
            if (Fresh("O8b", true, out t, out m, out o, out before))
            {
                Ran("O8b");
                m.pawn.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Prisoner);
                Expect(PurchaseOrders.ById(o.id) == null && Near(Stock(t, textiles), before, 1e-4f), $"O8b: after the capture the order is {(PurchaseOrders.ById(o.id) == null ? "ended" : "open")}, stock {Stock(t, textiles) - before:+0.####;-0.####;0} from the start");
                float stock = Stock(t, textiles);
                m.pawn.guest.SetGuestStatus(null);
                Expect(m.status == FigureStatus.Active && Comp.purchaseOrders.Count == 0 && Stock(t, textiles) == stock, $"O8b: freed, the merchant is {m.status}, {Comp.purchaseOrders.Count} orders, stock {Stock(t, textiles) - stock:+0.####;-0.####;0}");
            }
            if (Fresh("O8c", false, out t, out m, out o, out before))
            {
                Figure heir = Careers.Retire(Comp, m);
                if (heir == null) Fixture("O8c", "the merchant could not retire");
                else
                {
                    made.Add(heir);
                    Ran("O8c");
                    Expect(PurchaseOrders.ById(o.id) == null && Near(Stock(t, textiles), before, 1e-4f), $"O8c: after retirement the order is {(PurchaseOrders.ById(o.id) == null ? "ended" : "open")}, stock {Stock(t, textiles) - before:+0.####;-0.####;0} from the start");
                    Expect(PurchaseOrders.ForFigure(heir.id) == null, "O8c: the heir inherited the order");
                }
            }
            if (Fresh("O8d", false, out t, out m, out o, out before))
            {
                Ran("O8d");
                // The crowd replaces the roster: only fixture figures are prunable, never a figure of the world.
                List<Figure> saved = Comp.figures;
                var crowd = new List<Figure> { m };
                while (crowd.Count < Figures.MaxFigures) crowd.Add(new Figure { id = Comp.NextId(), role = FigureRole.Traveller, status = FigureStatus.Active, name = "filler", visits = 100 });
                Comp.figures = crowd;
                Figures.ResetCache();
                try
                {
                    Pawn extra = CommissionChecks.NewPawn(t.Faction);
                    Find.WorldPawns.PassToWorld(extra);
                    var roster = new List<Figure>(crowd);
                    Figure added = Figures.Register(extra, FigureRole.Traveller, t.Town);
                    var lost = roster.Where(f => !crowd.Contains(f)).ToList();
                    Expect(added != null && lost.Count == 1 && ReferenceEquals(lost[0], m),
                        $"O8d: pruning forgot {(lost.Count == 1 ? lost[0].name : lost.Count + " figures")} instead of the merchant (registered {added != null})");
                }
                finally
                {
                    Comp.figures = saved;
                    Figures.ResetCache();
                }
                Expect(PurchaseOrders.ById(o.id) == null && Near(Stock(t, textiles), before, 1e-4f), $"O8d: after pruning the order is {(PurchaseOrders.ById(o.id) == null ? "ended" : "open")}, stock {Stock(t, textiles) - before:+0.####;-0.####;0} from the start");
            }
            Fix te = PickTown(textiles);
            if (te == null) Fixture("O8e", "no further town (without a merchant yet) whose people can make textiles");
            if (te != null)
            {
                // The crowd replaces the roster: both registrations prune the crowd, never a figure of the world.
                List<Figure> savedRoster = Comp.figures;
                var crowd = new List<Figure>();
                while (crowd.Count < Figures.MaxFigures) crowd.Add(new Figure { id = Comp.NextId(), role = FigureRole.Traveller, status = FigureStatus.Active, name = "filler", visits = 100 });
                Comp.figures = crowd;
                Figures.ResetCache();
                try
                {
                    Figure older = Merchant("O8e", te);
                    if (older != null)
                    {
                        OnMap(older);
                        older.pawn.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Prisoner);
                        Pawn pb = CommissionChecks.NewPawn(te.Faction);
                        Find.WorldPawns.PassToWorld(pb);
                        // Registering into a full roster prunes it: the elder stays the town's merchant until the newer one is in.
                        Figures.PruneProtectId = older.id;
                        Figure newer;
                        try { newer = Figures.Register(pb, FigureRole.Merchant, te.Town); }
                        finally { Figures.PruneProtectId = -1; }
                        if (newer == null) Fixture("O8e", "no second merchant");
                        else
                        {
                            made.Add(newer);
                            Surplus(te, textiles);
                            float start = Stock(te, textiles);
                            PurchaseOrder ob = Placed("O8e", te, newer, textiles);
                            if (ob != null)
                            {
                                Ran("O8e");
                                Leave(newer);
                                // Park the other orders out of the live list instead of replacing it: DailyCheck ends ob
                                // on the world's list, so the leftover check inspects the list that actually held ob.
                                List<PurchaseOrder> liveOrders = Comp.purchaseOrders;
                                var parked = liveOrders.Where(x => x != ob).ToList();
                                foreach (PurchaseOrder x in parked) liveOrders.Remove(x);
                                try
                                {
                                    Expect(PurchaseOrders.OriginFor(te.Faction, map) == te.Town, "O8e: with the older merchant a prisoner the newer one's order does not route its caravan");
                                    older.pawn.guest.SetGuestStatus(null);
                                    Expect(PurchaseOrders.OriginFor(te.Faction, map) == null, "O8e: with the older merchant free again the newer one's order still routes a caravan");
                                    PurchaseOrders.DailyCheck(Comp);
                                    Expect(PurchaseOrders.ById(ob.id) == null && Near(Stock(te, textiles), start, 1e-4f), $"O8e: the daily check left the newer merchant's order {(PurchaseOrders.ById(ob.id) == null ? "ended" : "open")}, stock {Stock(te, textiles) - start:+0.####;-0.####;0}");
                                }
                                finally { foreach (PurchaseOrder x in parked) liveOrders.Add(x); }
                                Expect(PurchaseOrders.ById(ob.id) == null, "O8e: the ended order is reintroduced into the world's list");
                            }
                        }
                    }
                }
                finally
                {
                    Comp.figures = savedRoster;
                    Figures.ResetCache();
                }
            }
            if (Fresh("O8f", false, out t, out m, out o, out before))
            {
                Faction other = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(x => x != t.Faction && !x.IsPlayer && !x.defeated && x.def.humanlikeFaction);
                if (other == null) Fixture("O8f", "no other faction");
                else
                {
                    Ran("O8f");
                    m.pawn.SetFaction(other);
                    try
                    {
                        PurchaseOrders.DailyCheck(Comp);
                        Expect(PurchaseOrders.ById(o.id) == null && Near(Stock(t, textiles), before, 1e-4f), $"O8f: after the merchant changed faction the order is {(PurchaseOrders.ById(o.id) == null ? "ended" : "open")}, stock {Stock(t, textiles) - before:+0.####;-0.####;0}");
                    }
                    finally
                    {
                        m.pawn.SetFaction(t.Faction);
                    }
                }
            }
            if (Fresh("O8g", false, out t, out m, out o, out before))
            {
                Ran("O8g");
                Comp.figures.Remove(m);
                try
                {
                    PurchaseOrders.DailyCheck(Comp);
                    Expect(PurchaseOrders.ById(o.id) == null && Near(Stock(t, textiles), before, 1e-4f), $"O8g: with the figure forgotten the order is {(PurchaseOrders.ById(o.id) == null ? "ended" : "open")}, stock {Stock(t, textiles) - before:+0.####;-0.####;0}");
                }
                finally
                {
                    Comp.figures.Add(m);
                }
            }
        }


        private static void Validation()
        {
            if (!Fresh("O9", false, out Fix t, out Figure m, out PurchaseOrder o, out float before)) return;
            Reached();
            Ran("O9e");
            Ran("O9d");
            PurchaseOrders.DailyCheck(Comp);
            Expect(PurchaseOrders.ById(o.id) != null, "O9e: a valid order did not survive the daily check");
            o.expiresTick = Now - 1;
            ClearMessages();
            PurchaseOrders.DailyCheck(Comp);
            Expect(PurchaseOrders.ById(o.id) == null && Near(Stock(t, textiles), before, 1e-4f) && MessageCount() == 1, $"O9d: an expired order is {(PurchaseOrders.ById(o.id) == null ? "ended" : "open")}, stock {Stock(t, textiles) - before:+0.####;-0.####;0}, {MessageCount()} messages");
            List<Message> lapse = ((IList)messagesField.GetValue(null)).Cast<Message>().ToList();
            Expect(lapse.Count == 1 && lapse[0].def == MessageTypeDefOf.NeutralEvent && Find.Archive.Contains(lapse[0]),
                $"O9d: the lapse was told as {string.Join("; ", lapse.Select(x => $"{x.def?.defName} '{x.text}'"))}, expected one NeutralEvent kept in the history, like any order's");
            // The town changes hands to a faction other than its own (picked after the town, so it can never be the owner already).
            Fix tc = PickTown(textiles, x => SettlementOps.CapitalOf(x.Faction) != x.Town && x.Faction != t.Faction);
            Figure mc = tc == null ? null : Merchant("O9a", tc);
            Faction other = tc == null ? null : Find.FactionManager.AllFactionsListForReading.FirstOrDefault(x => x != tc.Faction && !x.IsPlayer && !x.defeated && x.def.humanlikeFaction && !x.def.permanentEnemy);
            if (tc == null || other == null) Fixture("O9a", tc == null ? "no further town of another faction than the first case's" : "no faction other than the town's own");
            else if (mc != null)
            {
                Surplus(tc, textiles);
                float startC = Stock(tc, textiles);
                PurchaseOrder oc = Placed("O9a", tc, mc, textiles);
                if (oc != null)
                {
                    Leave(mc);
                    Faction owner = tc.Faction;
                    tc.Town.SetFaction(other);
                    try
                    {
                        if (tc.Town.Faction != other || other == owner) Fixture("O9a", $"the town did not change hands (owner {owner.Name}, now {tc.Town.Faction?.Name})");
                        Ran("O9a");
                        PurchaseOrders.DailyCheck(Comp);
                        Expect(PurchaseOrders.ById(oc.id) == null && Near(Stock(tc, textiles), startC, 1e-4f), $"O9a: after the town changed hands the order is {(PurchaseOrders.ById(oc.id) == null ? "ended" : "open")}, stock {Stock(tc, textiles) - startC:+0.####;-0.####;0} from the start");
                    }
                    finally
                    {
                        tc.Town.SetFaction(owner);
                    }
                    Surplus(tc, textiles);
                    PurchaseOrder oc2 = Placed("O9a2", tc, mc, textiles);
                    if (oc2 != null)
                    {
                        Leave(mc);
                        tc.Town.SetFaction(other);
                        if (tc.Town.Faction != other || other == owner) Fixture("O9a2", $"the town did not change hands (owner {owner.Name}, now {tc.Town.Faction?.Name})");
                        tc.Town.SetFaction(owner);
                        if (tc.Town.Faction != owner) Fixture("O9a2", "the town did not go back to its owner");
                        Ran("O9a2");
                        PurchaseOrders.DailyCheck(Comp);
                        Expect(PurchaseOrders.ById(oc2.id) != null, "O9a2: a town taken and given back in the same day ended the order");
                    }
                }
            }
            Fix tb = PickTown(textiles);
            if (tb == null) Fixture("O9b", "no town");
            else if (!Expansion.TryFindSite(tb.Faction, tb.Town.Tile, out PlanetTile site)) Skip("O9b: no site");
            else
            {
                Settlement d = SettlementOps.Found(tb.Faction, site, 70f);
                Settlement d2 = null;
                try
                {
                    CompSettlementLife dl = d?.GetComponent<CompSettlementLife>();
                    if (dl == null || !dl.Active) Skip("O9b: no site");
                    else
                    {
                        var df = new Fix { fs = tb.fs, life = dl };
                        if (dl.consumptionPerCapita == null) SettlementEconomy.RecomputeProfile(dl);
                        Figure md = Merchant("O9b", df);
                        if (md != null)
                        {
                            Surplus(df, textiles);
                            PurchaseOrder od = Placed("O9b", df, md, textiles);
                            if (od != null)
                            {
                                Leave(md);
                                d.Destroy();
                                d2 = SettlementOps.Found(tb.Faction, site, 70f);
                                CompSettlementLife d2l = d2?.GetComponent<CompSettlementLife>();
                                if (d2l == null) Fixture("O9b", "the town could not be founded again");
                                else
                                {
                                    Ran("O9b");
                                    float[] fresh = (float[])d2l.stock.Clone();
                                    double total = AllStock();
                                    PurchaseOrders.DailyCheck(Comp);
                                    Expect(PurchaseOrders.ById(od.id) == null, "O9b: the order for a destroyed town is still open");
                                    Expect(Math.Abs(AllStock() - total) < 1e-3 && d2l.stock.SequenceEqual(fresh), "O9b: the units of a destroyed town went to another town or to its successor");
                                }
                            }
                        }
                    }
                }
                finally
                {
                    if (d2 != null && !d2.Destroyed) d2.Destroy();
                    if (d != null && !d.Destroyed) d.Destroy();
                }
            }
            Fix th = PickTown(textiles, x => x.Faction != t.Faction);
            if (th == null) Fixture("O9c", "no further town of another faction than the first case's");
            Figure mh = th == null ? null : Merchant("O9c", th);
            if (mh != null)
            {
                Surplus(th, textiles);
                float startH = Stock(th, textiles);
                PurchaseOrder oh = Placed("O9c", th, mh, textiles);
                if (oh != null)
                {
                    Ran("O9c");
                    Leave(mh);
                    Faction player = Faction.OfPlayer;
                    FactionRelation to = th.Faction.RelationWith(player), from = player.RelationWith(th.Faction);
                    (FactionRelationKind kindTo, int goodwillTo, FactionRelationKind kindFrom, int goodwillFrom) = (to.kind, to.baseGoodwill, from.kind, from.baseGoodwill);
                    to.kind = from.kind = FactionRelationKind.Hostile;
                    to.baseGoodwill = from.baseGoodwill = -75;
                    try
                    {
                        PurchaseOrders.DailyCheck(Comp);
                        Expect(PurchaseOrders.ById(oh.id) == null && Near(Stock(th, textiles), startH, 1e-4f), $"O9c: with the faction hostile the order is {(PurchaseOrders.ById(oh.id) == null ? "ended" : "open")}, stock {Stock(th, textiles) - startH:+0.####;-0.####;0}");
                    }
                    finally
                    {
                        (to.kind, to.baseGoodwill, from.kind, from.baseGoodwill) = (kindTo, goodwillTo, kindFrom, goodwillFrom);
                    }
                }
            }
            if (Fresh("O9f", false, out t, out m, out o, out before))
            {
                Ran("O9f");
                o.thing = null;
                PurchaseOrders.DailyCheck(Comp);
                Expect(PurchaseOrders.ById(o.id) == null && Near(Stock(t, textiles), before, 1e-4f), $"O9f: an order with no thing is {(PurchaseOrders.ById(o.id) == null ? "ended" : "open")}, stock {Stock(t, textiles) - before:+0.####;-0.####;0}");
            }
            if (Fresh("O9f2", false, out t, out m, out o, out before))
            {
                Ran("O9f2");
                float after = Stock(t, textiles);
                int errors = AutoTest.ErrorCount;
                o.commodity = null;
                PurchaseOrders.DailyCheck(Comp);
                Expect(PurchaseOrders.ById(o.id) == null && Stock(t, textiles) == after && AutoTest.ErrorCount == errors, $"O9f: an order with no commodity is {(PurchaseOrders.ById(o.id) == null ? "ended" : "open")}, stock {Stock(t, textiles) - after:+0.####;-0.####;0}, errors {AutoTest.ErrorCount - errors}");
            }
            if (Fresh("O9h", false, out t, out m, out o, out before))
            {
                ChoiceLetter_Purchase letter = Visit(m, t, o);
                if (letter == null) Fixture("O9h", "no letter for the order");
                else
                {
                    Ran("O9h");
                    Silver(map, o.price + 7);
                    float treasury = t.fs.treasury;
                    int stacks = ThingsOf(o.thing).Count;
                    o.expiresTick = Now - 1;
                    bool answered = PurchaseOrders.Accept(letter);
                    Expect(answered && PurchaseOrders.ById(o.id) == null && Demands.ColonySilver(map) == o.price + 7 && Near(Stock(t, textiles), before, 1e-4f) && t.fs.treasury == treasury && ThingsOf(o.thing).Count == stacks,
                        $"O9h: paying an expired order: answered {answered}, order {(PurchaseOrders.ById(o.id) == null ? "ended" : "open")}, silver {Demands.ColonySilver(map) - o.price - 7:+0;-0;0}, stock {Stock(t, textiles) - before:+0.####;-0.####;0}, treasury {t.fs.treasury - treasury:+0.##;-0.##;0}, stacks {ThingsOf(o.thing).Count - stacks:+0;-0;0}");
                }
            }
            Ran("O9g");
            List<PurchaseOrder> list = Comp.purchaseOrders;
            Comp.purchaseOrders = null;
            PurchaseOrders.Normalize(Comp);
            Expect(Comp.purchaseOrders != null && Comp.purchaseOrders.Count == 0, "O9g: a missing list was not made");
            Comp.purchaseOrders = new List<PurchaseOrder> { null };
            PurchaseOrders.Normalize(Comp);
            Expect(Comp.purchaseOrders.Count == 0, "O9g: a null entry was not removed");
            Comp.purchaseOrders = list;
        }

        private static double AllStock()
        {
            double sum = 0d;
            foreach (CompSettlementLife s in Comp.factionStates.SelectMany(x => x.settlements))
                foreach (float v in s.stock) sum += v;
            return sum;
        }


        private sealed class Route
        {
            public Fix town;
            public int seed;
        }

        /// <summary>A town of a faction that can send caravans, outside the five nearest or one the draw does not pick under a seed; null
        /// with the reason.</summary>
        private static Route FindRoute(out string skip)
        {
            skip = null;
            if (!Bridge.TraderWorkerSwapped)
            {
                skip = "worker not swapped";
                return null;
            }
            bool allowed = false, many = false;
            foreach (FactionState fs in Comp.factionStates.Where(x => x.faction != null && !x.faction.defeated && !x.faction.def.permanentEnemy && FactionState.IsSimulated(x.faction)).OrderBy(x => x.faction.HostileTo(Faction.OfPlayer) ? 1 : 0))
            {
                if (!Bridge.PartiesAllowed(fs.faction)) continue;
                allowed = true;
                List<CompSettlementLife> cands = fs.settlements.Where(s => s.Active && Find.WorldReachability.CanReach(s.Settlement.Tile, map.Tile)).OrderBy(s => Find.WorldGrid.ApproxDistanceInTiles(s.Settlement.Tile, map.Tile)).ToList();
                if (cands.Count < 2) continue;
                many = true;
                for (int i = cands.Count - 1; i >= 0; i--)
                {
                    CompSettlementLife s = cands[i];
                    if (usedTowns.Contains(s.Settlement.ID) || Figures.FindFor(s.Settlement.ID, FigureRole.Merchant) != null) continue;
                    if (i >= 5) return new Route { town = new Fix { fs = fs, life = s }, seed = 0 };
                    for (int seed = 0; seed < 50; seed++)
                    {
                        Rand.PushState(seed);
                        Settlement pick = Bridge.PickSource(fs.faction, map.Tile, needStrength: false);
                        Rand.PopState();
                        if (pick != null && pick != s.Settlement) return new Route { town = new Fix { fs = fs, life = s }, seed = seed };
                    }
                }
            }
            skip = !allowed ? "parties not allowed" : !many ? "one town" : "one town";
            return null;
        }

        private static WorldParty Dispatch(Faction f, int seed, out bool ok)
        {
            if (!preferredWas.ContainsKey(f.loadID)) preferredWas[f.loadID] = Bridge.PreferredTradeSource.TryGetValue(f.loadID, out int was) ? was : (int?)null;
            Bridge.PreferredTradeSource.Remove(f.loadID);
            var before = new HashSet<int>(WorldParty.All.Select(p => p.ID));
            var parms = new IncidentParms { target = map, faction = f };
            Rand.PushState(seed);
            try
            {
                ok = Bridge.TryDispatchTraders(IncidentDefOf.TraderCaravanArrival, parms);
            }
            finally
            {
                Rand.PopState();
            }
            return WorldParty.All.FirstOrDefault(p => !before.Contains(p.ID) && p.kind == LWPartyDefOf.LW_Merchants && p.Faction == f);
        }

        private static void Routing()
        {
            Fix t = PickTown(textiles);
            Figure m = t == null ? null : Merchant("O10", t);
            if (m == null)
            {
                Fixture("O10", "no town and merchant");
                return;
            }
            Reached();
            PurchaseOrder o = Placed("O10", t, m, textiles);
            if (o == null) return;
            Leave(m);
            int routed = PurchaseOrders.StatRouted;
            Settlement origin = PurchaseOrders.OriginFor(t.Faction, map);
            Expect(origin == t.Town && PurchaseOrders.StatRouted == routed + 1, $"O10a: the origin for the faction is {origin?.Label ?? "none"} (routed +{PurchaseOrders.StatRouted - routed})");
            OnMap(m);
            Expect(PurchaseOrders.OriginFor(t.Faction, map) == null, "O10b: a merchant on the map still routes a caravan");
            Leave(m);
            Faction other = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(x => x != t.Faction && !x.IsPlayer && !x.defeated);
            Expect(other == null || PurchaseOrders.OriginFor(other, map) == null, "O10b: another faction's caravan is routed to this order's town");
            LivingWorldMod.Stored.purchaseOrders = false;
            Expect(PurchaseOrders.OriginFor(t.Faction, map) == null, "O10b: the setting off still routes a caravan");
            LivingWorldMod.Stored.purchaseOrders = true;
            Comp.purchaseOrders.Clear();
            Expect(PurchaseOrders.OriginFor(t.Faction, map) == null, "O10b: with no order a caravan is routed");
            Route r = FindRoute(out string skip);
            if (r == null)
            {
                Skip("O10c: " + skip);
                return;
            }
            Prepare(r.town);
            usedTowns.Add(r.town.Town.ID);
            Figure mr = Merchant("O10c", r.town);
            PurchaseOrder or = mr == null ? null : Placed("O10c", r.town, mr, textiles);
            if (or == null) return;
            Leave(mr);
            WorldParty party = Dispatch(r.town.Faction, r.seed, out bool ok);
            Ran("O10c");
            try
            {
                Expect(ok && party != null, $"O10c: the dispatch {(ok ? "made no merchants" : "failed")}");
                Expect(party != null && party.originId == r.town.Town.ID, $"O10c: the caravan comes from {party?.originName ?? "nowhere"}, not from {r.town.Town.Label} (seed {r.seed})");
            }
            finally
            {
                party?.Disband();
            }
        }

        private static void RealArrival()
        {
            Route r = FindRoute(out string skip);
            if (r == null)
            {
                Skip("O11: no town whose merchant can come");
                Log.Message($"[LivingWorld:test] purchases: O11 route: {skip}");
                return;
            }
            Prepare(r.town);
            usedTowns.Add(r.town.Town.ID);
            Figure m = Merchant("O11", r.town);
            PurchaseOrder o = m == null ? null : Placed("O11", r.town, m, textiles);
            if (o == null) return;
            Reached();
            (int id, int price, int count, ThingDef def) = (o.id, o.price, o.count, o.thing);
            Leave(m);
            Faction f = r.town.Faction;
            WorldParty party = Dispatch(f, r.seed, out bool ok);
            if (party == null)
            {
                Fixture("O11", $"the dispatch made no merchants (ok {ok})");
                return;
            }
            Lord lord = null;
            try
            {
                bool done = Bridge.ExecuteDeferred(party, ContextKind.Trade, out DeferredOutcome outcome);
                Expect(done && outcome == DeferredOutcome.Done, $"O11: the arrival ended {outcome} (executed {done})");
                lord = m.pawn.GetLord();
                Expect(m.pawn.Spawned && lord != null, "O11: the merchant was not swapped into the caravan");
                List<ChoiceLetter_Purchase> letters = PurchaseLetters(id);
                Expect(letters.Count == 1, $"O11: {letters.Count} delivery letters after the arrival");
                if (letters.Count == 1)
                {
                    Silver(map, price + 7);
                    float treasury = r.town.fs.treasury;
                    List<Thing> before = ThingsOf(def);
                    bool paid = PurchaseOrders.Accept(letters[0]);
                    Expect(paid && Demands.ColonySilver(map) == 7 && ThingsOf(def).Except(before).Count(x => x.stackCount == count) == 1 && Near(r.town.fs.treasury, treasury + price, 1e-2f) && PurchaseOrders.ById(id) == null,
                        $"O11: paying the arrival's letter: paid {paid}, silver left {Demands.ColonySilver(map)}, new stacks {ThingsOf(def).Except(before).Count()}, treasury {r.town.fs.treasury - treasury:+0.##;-0.##;0} of {price}");
                }
            }
            finally
            {
                CleanArrival(party, m, lord);
            }
            Fix t2 = PickTown(textiles);
            if (t2 == null) Fixture("O11b", "no further town (without a merchant yet) whose people can make textiles");
            Figure m2 = t2 == null ? null : Merchant("O11b", t2);
            PurchaseOrder o2 = m2 == null ? null : Placed("O11b", t2, m2, textiles);
            if (o2 != null)
            {
                Ran("O11b");
                Leave(m2);
                PurchaseOrders.Notify_MerchantOnMap(m2, t2.Town, map);
                Expect(PurchaseLetters(o2.id).Count == 0, "O11b: a merchant who is not spawned got a delivery letter");
            }
        }


        private static void VanillaArrival()
        {
            LivingWorldSettings s = LivingWorldMod.Settings;
            (bool parties, int max) = (s.worldParties, s.maxParties);
            try
            {
                VanillaArrivalOnce("O15a", () => s.worldParties = false);
                s.worldParties = parties;
                VanillaArrivalOnce("O15b", () => s.maxParties = WorldParty.All.Count);
            }
            finally
            {
                s.worldParties = parties;
                s.maxParties = max;
            }
        }

        /// <summary>A caravan trader kind of the faction that needs no permit and no ideology (vanilla draws one by commonality and fails
        /// when none is left).</summary>
        private static TraderKindDef Kind(Faction f) =>
            f.def.caravanTraderKinds.FirstOrDefault(k => k.permitRequiredForTrading == null && k.category != "Slaver" && (k.faction == null || k.faction == f.def) && k.CalculatedCommonality > 0f);

        /// <summary>No party can be made (<paramref name="noRoom"/>), so the faction's TraderCaravanArrival arrives the vanilla way, from a
        /// town that is not the nearest: it still brings the ordering town's merchant, once.</summary>
        private static void VanillaArrivalOnce(string sub, Action noRoom)
        {
            Fix t = PickTown(textiles, x => Kind(x.Faction) != null && Bridge.NearestSettlement(x.Faction, map.Tile) != x.Town);
            if (t == null)
            {
                Skip($"{sub}: no town that is not its faction's nearest");
                return;
            }
            Reached();
            Figure m = Merchant(sub, t);
            PurchaseOrder o = m == null ? null : Placed(sub, t, m, textiles);
            if (o == null) return;
            (int id, int price, int count, ThingDef def) = (o.id, o.price, o.count, o.thing);
            Leave(m);
            // A pre-existing preferred-seller hint rides into the vanilla arrival and becomes its caravan origin ahead of
            // the ordering town (Bridge.RunDirectTrade), so the gate clears it first; Cleanup restores what was saved.
            if (!preferredWas.ContainsKey(t.Faction.loadID)) preferredWas[t.Faction.loadID] = Bridge.PreferredTradeSource.TryGetValue(t.Faction.loadID, out int was) ? was : (int?)null;
            Bridge.PreferredTradeSource.Remove(t.Faction.loadID);
            // A vanilla caravan takes its ordering town from the open orders, so the case needs its merchant free to be
            // swapped in and its own order to be the one that resolves.
            Settlement routed = m.Available ? PurchaseOrders.OriginFor(t.Faction, map) : null;
            string blocked = !m.Available
                ? $"the merchant of {t.Town.Label} is not free to swap in (alive {m.Alive}, reserved {Couriers.Reserved(m.pawn)}, spawned {m.pawn.Spawned}, in world pawns {Find.WorldPawns.Contains(m.pawn)}, situation {Find.WorldPawns.GetSituation(m.pawn)})"
                : routed != null && routed.ID == t.Town.ID ? null
                : $"the faction routes its caravan from {routed?.Label ?? "none"}, not {t.Town.Label}";
            if (blocked != null)
            {
                Skip($"{sub}: {blocked}");
                return;
            }
            noRoom();
            Ran(sub);
            Faction f = t.Faction;
            (int parties, int merchants) = (WorldParty.All.Count, Bridge.StatMerchants);
            // A free pawn of the faction already in the world: the vanilla worker may reuse it (it lists reused pawns among spawned ones);
            // cleanup leaves it alone. Generated new (never reused, no relations), so the fixture owns it and may destroy it at the end.
            Pawn bystander = PawnGenerator.GeneratePawn(new PawnGenerationRequest(f.RandomPawnKind(), f, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true, canGeneratePawnRelations: false));
            if (!Find.WorldPawns.Contains(bystander)) Find.WorldPawns.PassToWorld(bystander);
            var worldBefore = new HashSet<Pawn>(Find.WorldPawns.AllPawnsAliveOrDead) { m.pawn };
            List<Pawn> aliveBefore = Find.WorldPawns.AllPawnsAlive.Where(p => p != m.pawn).ToList();
            bool Gone(Pawn p) => p.Destroyed || p.Discarded || (!p.Spawned && !Find.WorldPawns.Contains(p));
            var lordsBefore = new HashSet<Lord>(map.lordManager.lords);
            var contextsBefore = new HashSet<IncidentContext>(Comp.contexts);
            IncidentParms parms = StorytellerUtility.DefaultParmsNow(IncidentDefOf.TraderCaravanArrival.category, map);
            parms.faction = f;
            parms.traderKind = Kind(f);
            parms.storeGeneratedNeutralPawns = new List<Pawn> { bystander };
            bool ok = IncidentDefOf.TraderCaravanArrival.Worker.TryExecute(parms);
            List<Lord> made = map.lordManager.lords.Where(l => !lordsBefore.Contains(l)).ToList();
            try
            {
                Expect(!Bridge.PartiesAllowed(f), $"{sub}: fixture: a party could still be made");
                Expect(ok && made.Count > 0, $"{sub}: the vanilla caravan did not arrive (executed {ok}, {made.Count} new lords, {parms.storeGeneratedNeutralPawns.Count} pawns spawned, trader kind {parms.traderKind?.defName ?? "none"}, spawn centre {parms.spawnCenter})");
                Expect(WorldParty.All.Count == parties && Bridge.StatMerchants == merchants, $"{sub}: the caravan was dispatched as a party (parties {WorldParty.All.Count - parties:+0;-0;0}, merchants {Bridge.StatMerchants - merchants:+0;-0;0})");
                Lord lord = m.pawn.GetLord();
                bool swapped = m.pawn.Spawned && lord != null && made.Contains(lord);
                // A failed swap names every precondition that broke: the order, the figure's freedom, the preferred-seller hint, the
                // caravan's own trader and origin, and the lord/membership the assertion also checks.
                Figure gone = Figures.ById(m.id);
                string notSwapped = swapped ? "" : $" (order open={PurchaseOrders.ById(o.id) != null}, figure alive={gone?.Alive}, reserved={gone != null && Couriers.Reserved(gone.pawn)}, spawned={gone?.pawn.Spawned}, lord present={lord != null}, lord among new lords={lord != null && made.Contains(lord)}, faction ok={gone != null && gone.pawn.Faction?.loadID == gone.factionId}, in world pawns={Find.WorldPawns.Contains(m.pawn)}, situation={(gone != null ? Find.WorldPawns.GetSituation(gone.pawn) : WorldPawnSituation.None)}, hint={(Bridge.PreferredTradeSource.TryGetValue(f.loadID, out int hid) ? hid.ToString() : "none")}, caravan traders={string.Join(",", made.Select(l => TraderCaravanUtility.FindTrader(l)?.LabelShort ?? "none"))}, caravan origins={string.Join(",", made.Select(l => Bridge.ContextOf(l)?.originName ?? "none"))})";
                Expect(swapped, $"{sub}: the merchant of {t.Town.Label} was not swapped into the vanilla caravan{notSwapped}");
                IncidentContext ctx = Bridge.ContextOf(lord);
                Expect(ctx != null && ctx.originId == t.Town.ID, $"{sub}: the caravan's origin is {ctx?.originName ?? "none"}, not {t.Town.Label}");
                List<ChoiceLetter_Purchase> letters = PurchaseLetters(id);
                Expect(letters.Count == 1, $"{sub}: {letters.Count} delivery letters after the vanilla arrival");
                if (letters.Count == 1)
                {
                    Silver(map, price + 7);
                    float treasury = t.fs.treasury;
                    List<Thing> before = ThingsOf(def);
                    bool paid = PurchaseOrders.Accept(letters[0]);
                    Expect(paid && Demands.ColonySilver(map) == 7 && ThingsOf(def).Except(before).Count(x => x.stackCount == count) == 1 && Near(t.fs.treasury, treasury + price, 1e-2f) && PurchaseOrders.ById(id) == null && PurchaseLetters(id).Count == 0,
                        $"{sub}: paying the vanilla arrival's letter: paid {paid}, silver left {Demands.ColonySilver(map)}, new stacks {ThingsOf(def).Except(before).Count()}, treasury {t.fs.treasury - treasury:+0.##;-0.##;0} of {price}");
                }
            }
            finally
            {
                // The vanilla worker itself may take a pre-existing pawn out of the world (not the cleanup's doing): only a pawn the
                // cleanup lost is a failure.
                HashSet<Pawn> goneBefore = aliveBefore.Where(Gone).ToHashSet();
                foreach (Lord l in made) CleanArrival(null, m, l, worldBefore);
                // Only what the arrival made goes: a pawn that was in the world before it (reused by the worker) is put back, not
                // destroyed.
                foreach (Pawn p in parms.storeGeneratedNeutralPawns.Concat(Find.WorldPawns.AllPawnsAliveOrDead).Distinct().ToList())
                    Discard(p, worldBefore);
                Comp.contexts.RemoveAll(c => !contextsBefore.Contains(c));
                Pawn lost = aliveBefore.FirstOrDefault(p => Gone(p) && !goneBefore.Contains(p));
                Expect(lost == null, $"{sub}: the cleanup removed a pawn that was in the world before the arrival ({lost?.LabelShort}: destroyed {lost?.Destroyed}, discarded {lost?.Discarded})");
                if (!bystander.Destroyed && !bystander.Discarded) bystander.Destroy();
            }
        }

        /// <summary>Destroys <paramref name="p"/> unless it existed before (<paramref name="before"/>); a pre-existing pawn is sent back to
        /// the world pawns.</summary>
        private static void Discard(Pawn p, HashSet<Pawn> before)
        {
            if (p.Destroyed || p.Discarded) return;
            if (before == null || !before.Contains(p))
            {
                p.Destroy();
                return;
            }
            if (p.Spawned) p.DeSpawn();
            if (!Find.WorldPawns.Contains(p)) Find.WorldPawns.PassToWorld(p);
        }

        private static void CleanArrival(WorldParty party, Figure m, Lord lord, HashSet<Pawn> before = null)
        {
            party?.Disband();
            lord ??= m.pawn.GetLord();
            Map lordMap = lord?.Map;
            foreach (Pawn p in (lord?.ownedPawns ?? new List<Pawn>()).ToList())
            {
                if (p == m.pawn) continue;
                Discard(p, before);
            }
            if (m.pawn.Spawned)
            {
                m.pawn.GetLord()?.RemovePawn(m.pawn);
                Leave(m);
            }
            if (lord != null && lordMap != null && lordMap.lordManager.lords.Contains(lord)) lordMap.lordManager.RemoveLord(lord);
            if (lord != null) Comp.contexts.RemoveAll(c => c.lordId == lord.loadID);
        }


        private static void OffAndRemoval()
        {
            Fix t = PickTown(textiles);
            Figure m = t == null ? null : Merchant("O13", t);
            if (m == null)
            {
                Fixture("O13", "no town and merchant");
                return;
            }
            Reached();
            Surplus(t, textiles);
            float before = Stock(t, textiles);
            PurchaseOrder o = Placed("O13", t, m, textiles);
            if (o == null) return;
            Ran("O13a");
            LivingWorldMod.Stored.purchaseOrders = false;
            PurchaseOrders.Notify_MerchantOnMap(m, t.Town, map);
            Expect(PurchaseLetters(o.id).Count == 0, "O13a: a merchant on the map sent a letter with the setting off");
            PurchaseOrders.DailyCheck(Comp);
            Expect(PurchaseOrders.ById(o.id) == null && Near(Stock(t, textiles), before, 1e-4f), $"O13a: the daily check with the setting off left the order {(PurchaseOrders.ById(o.id) == null ? "ended" : "open")}, stock {Stock(t, textiles) - before:+0.####;-0.####;0}");
            LivingWorldMod.Stored.purchaseOrders = true;
            try
            {
                Comp.historyFailed = true;
                Expect(!PurchaseOrders.Active && PurchaseOrders.Place(m.id, textiles, o.price, map) == null
                    && Near(Stock(t, textiles), before, 1e-4f), "O13: a failed history accepted a reservation");
            }
            finally { Comp.historyFailed = false; }
            Fix u = PickTown(textiles);
            if (u == null) Fixture("O13b", "no further town (without a merchant yet) whose people can make textiles");
            Figure n = u == null ? null : Merchant("O13b", u);
            if (n == null) return;
            Surplus(u, textiles);
            Surplus(t, textiles);
            (float beforeT, float beforeU) = (Stock(t, textiles), Stock(u, textiles));
            PurchaseOrder o1 = Placed("O13b", t, m, textiles), o2 = Placed("O13b", u, n, textiles);
            if (o1 == null || o2 == null) return;
            Ran("O13b");
            PurchaseOrders.Notify_PreparedForRemoval(Comp);
            Expect(Comp.purchaseOrders.Count == 0 && Near(Stock(t, textiles), beforeT, 1e-4f) && Near(Stock(u, textiles), beforeU, 1e-4f),
                $"O13b: preparing for removal left {Comp.purchaseOrders.Count} orders, stock {Stock(t, textiles) - beforeT:+0.####;-0.####;0} and {Stock(u, textiles) - beforeU:+0.####;-0.####;0} from the start");
        }

        private static void Legibility()
        {
            Fix t = PickTown(components);
            Figure m = t == null ? null : Merchant("O14", t);
            if (m == null)
            {
                Fixture("O14", "no town and merchant");
                return;
            }
            Reached();
            PurchaseOrder o = Placed("O14", t, m, components);
            if (o == null) return;
            Leave(m);
            int now = Now;
            List<Matter> rows = OpenMatters.Build(now).Where(x => x.kind == MatterKind.Purchase).ToList();
            Expect(rows.Count == 1, $"O14: {rows.Count} purchase rows in the open matters");
            if (rows.Count == 1)
            {
                Matter row = rows[0];
                Expect(row.what.Contains(m.name) && row.what.Contains(Commissions.LabelFor(o.thing, o.count)) && row.tradeKey.HasValue
                    && row.dueTick == o.expiresTick && !row.urgent, $"O14: the row reads '{row.what}' due {row.dueTick} (wanted {o.expiresTick}) urgent {row.urgent}");
                Expect(row.target.HasWorldObject && row.target.WorldObject == t.Town, "O14: the row of an order whose merchant is away does not point at the town");
            }
            OnMap(m);
            rows = OpenMatters.Build(now).Where(x => x.kind == MatterKind.Purchase).ToList();
            Expect(rows.Count == 1 && rows[0].target.HasThing && rows[0].target.Thing == m.pawn, "O14: the row of an order whose merchant is on the map does not point at them");
            var page = new Page_Region();
            page.RefreshMatters(now, 0, force: true, revision: LivingWorldComponent.Instance.chronicle.Revision);
            int purchaseBuilds = page.mattersBuilds;
            o.count++;
            try
            {
                page.RefreshMatters(now, 0, force: false, revision: LivingWorldComponent.Instance.chronicle.Revision);
                Expect(page.mattersBuilds == purchaseBuilds + 1, "O14: a purchase change did not invalidate the Region page");
            }
            finally { o.count--; }
            o.expiresTick = now + GenDate.TicksPerHour * 12;
            rows = OpenMatters.Build(now).Where(x => x.kind == MatterKind.Purchase).ToList();
            Expect(rows.Count == 1 && rows[0].urgent, "O14: an order 12 hours from lapsing is not urgent");
            o.expiresTick = now + OrderDays * GenDate.TicksPerDay;
            string line = Text("LW_Inspect_Purchase", t.Town.Label.Named("HOME"), o.count.Named("COUNT"), o.thing.label.Named("THING"), o.price.Named("SILVER"),
                (o.expiresTick - now).ToStringTicksToPeriod(allowSeconds: false).Named("LEFT"));
            string pane = PawnInspect.ExtraLines(m.pawn);
            Expect(pane != null && pane.Contains(line), $"O14: the merchant's inspect pane lacks '{line}'");
            string townLine = Text("LW_Inspect_TownPurchase", m.name.Named("NAME"), o.count.Named("COUNT"), o.thing.label.Named("THING"));
            Expect(t.life.InspectLines().Any(l => l.text == townLine), $"O14: the town's inspect string lacks '{townLine}'");
            LivingWorldMod.Stored.purchaseOrders = false;
            Expect(!OpenMatters.Build(now).Any(x => x.kind == MatterKind.Purchase) && !(PawnInspect.ExtraLines(m.pawn) ?? "").Contains(line) && !t.life.InspectLines().Any(l => l.text == townLine), "O14: the setting off still shows the order");
            LivingWorldMod.Stored.purchaseOrders = true;
            PurchaseOrders.End(o, PurchaseEnd.Lapsed);
            Expect(!OpenMatters.Build(now).Any(x => x.kind == MatterKind.Purchase) && !(PawnInspect.ExtraLines(m.pawn) ?? "").Contains(line) && !t.life.InspectLines().Any(l => l.text == townLine), "O14: an ended order is still shown");
        }


        private struct Saved
        {
            public int id, figure, town, owner, count, price, expires;
            public string commodity, thing;
            public float units;
        }

        /// <summary>A town of fixture O12 by id (the objects do not outlive the reload): what the fixture's surplus added to its textile
        /// stock, what its order holds, the stock when saved.</summary>
        private sealed class AcrossTown
        {
            public int id;
            public float surplus, units, stockAtSave;
        }

        private static bool acrossSet, acrossBroken, settingWas;
        private static readonly List<AcrossTown> acrossTowns = new List<AcrossTown>();
        private static readonly List<int> acrossFigures = new List<int>();
        private static Saved savedX;
        private static int savedY, savedYFigure, savedYTown, savedCount, savedYFaction;
        private static float savedYUnits;

        private static Saved Copy(PurchaseOrder o) => new Saved
        {
            id = o.id, figure = o.figureId, town = o.townId, owner = o.ownerFactionId, count = o.count, price = o.price, expires = o.expiresTick,
            commodity = o.commodity?.defName, thing = o.thing?.defName, units = o.units,
        };

        private static CompSettlementLife LifeById(int townId) => (LivingWorldComponent.WorldObjectById(townId) as Settlement)?.GetComponent<CompSettlementLife>();

        private static void AcrossSaveSetup()
        {
            acrossSet = acrossBroken = false;
            acrossTowns.Clear();
            acrossFigures.Clear();
            var thingsBefore = new HashSet<Thing>(Delivered());
            try
            {
                SetUpAcross();
            }
            catch (Exception e)
            {
                problems.Add($"purchases: O12: setup threw {e.GetType().Name}: {e.Message} ({e.StackTrace?.Split('\n').FirstOrDefault()?.Trim()})");
            }
            finally
            {
                // A setup that stopped half way leaves nothing behind: its orders end, its pawns go back, its towns have their stock again.
                if (!acrossSet) Unwind(thingsBefore);
            }
        }

        private static void SetUpAcross()
        {
            Comp.purchaseOrders.Clear();
            Fix tx = PickTown(textiles, x => !x.Faction.HostileTo(Faction.OfPlayer), restore: false);
            Fix ty = PickTown(textiles, x => !x.Faction.HostileTo(Faction.OfPlayer), restore: false);
            if (tx == null || ty == null)
            {
                Fixture("O12", "no two towns");
                return;
            }
            Figure fx = Merchant(tx), fy = Merchant(ty);
            if (fx == null || fy == null)
            {
                Fixture("O12", "no merchants");
                return;
            }
            made.Clear();
            acrossFigures.Add(fx.id);
            acrossFigures.Add(fy.id);
            (float wasX, float wasY) = (Stock(tx, textiles), Stock(ty, textiles));
            Surplus(tx, textiles);
            Surplus(ty, textiles);
            // Neither town is snapshotted (it is saved with the fixture's stock), so what the surplus added is kept for taking out again
            // after the reload.
            acrossTowns.Add(new AcrossTown { id = tx.Town.ID, surplus = wasX - Stock(tx, textiles) });
            acrossTowns.Add(new AcrossTown { id = ty.Town.ID, surplus = wasY - Stock(ty, textiles) });
            PurchaseOrder ox = Placed("O12", tx, fx, textiles), oy = Placed("O12", ty, fy, textiles);
            if (ox == null || oy == null) return;
            Leave(fx);
            ChoiceLetter_Purchase letter = Visit(fy, ty, oy);
            placedPawns.Clear();
            if (letter == null)
            {
                Fixture("O12", "no letter for the second order");
                return;
            }
            savedX = Copy(ox);
            (savedY, savedYFigure, savedYTown, savedYUnits, savedCount) = (oy.id, fy.id, ty.Town.ID, oy.units, Comp.purchaseOrders.Count);
            savedYFaction = ty.Faction.loadID;
            acrossTowns[0].units = ox.units;
            acrossTowns[1].units = oy.units;
            acrossSet = true;
            reached = true;
            casesDone++;
        }

        private static void BeforeSave()
        {
            if (!acrossSet) return;
            foreach (AcrossTown a in acrossTowns)
                if (LifeById(a.id) is CompSettlementLife life) a.stockAtSave = life.stock[textiles.index];
            PurchaseOrder x = PurchaseOrders.ById(savedX.id);
            if (x == null || PurchaseLetters(savedY).Count != 1 || Comp.purchaseOrders.Count != savedCount)
            {
                problems.Add($"purchases: O12: before the save the orders are gone already (X {x != null}, Y's letters {PurchaseLetters(savedY).Count}, {Comp.purchaseOrders.Count} open)");
                acrossBroken = true;
            }
        }

        private static void RestoreSetting() => LivingWorldMod.Stored.purchaseOrders = settingWas;

        /// <summary>Everything fixture O12 left, also after a half-way setup and the reload: orders ended, letters out, figures
        /// forgotten, pawns back, surplus taken out, setting as it was.</summary>
        private static void Unwind(HashSet<Thing> thingsBefore)
        {
            LivingWorldComponent comp = Comp;
            foreach (PurchaseOrder o in comp.purchaseOrders.ToList()) PurchaseOrders.End(o, PurchaseEnd.Removal);
            var pawns = acrossFigures.Select(id => Figures.ById(id)?.pawn).Where(p => p != null).Concat(made.Select(f => f.pawn)).Concat(placedPawns).Where(p => p != null).Distinct().ToList();
            foreach (Pawn p in pawns)
                if (p.Spawned) p.DeSpawn();
            foreach (Pawn p in pawns)
                if (!p.Spawned && !p.Dead && !p.Discarded && !Find.WorldPawns.Contains(p)) Find.WorldPawns.PassToWorld(p);
            placedPawns.Clear();
            comp.figures.RemoveAll(f => acrossFigures.Contains(f.id) || made.Contains(f));
            made.Clear();
            Figures.ResetCache();
            foreach (Thing t in Delivered().Where(t => !thingsBefore.Contains(t)).ToList()) t.Destroy();
            foreach (ChoiceLetter_Purchase l in PurchaseLetters()) Find.LetterStack.RemoveLetter(l);
            foreach (IArchivable a in Find.Archive.ArchivablesListForReading.Where(a => a is ChoiceLetter_Purchase).ToList()) Find.Archive.Remove(a);
            TakeSurplusOut(check: false);
            for (int i = undo.Count - 1; i >= 0; i--)
            {
                try
                {
                    undo[i]();
                }
                catch (Exception e)
                {
                    problems.Add($"purchases: O12: cleanup threw {e.GetType().Name}: {e.Message}");
                }
            }
            undo.Clear();
            comp.purchaseOrders.Clear();
            ClearMessages();
            RestoreSetting();
            Expect(pawns.All(p => !p.Spawned), "O12: a fixture pawn is still on the map after the cleanup");
        }

        /// <summary>The surplus the fixture added to each town's textile stock comes out again; the stock ends where the fixture found it
        /// apart from the days that passed.</summary>
        private static void TakeSurplusOut(bool check)
        {
            foreach (AcrossTown a in acrossTowns)
            {
                CompSettlementLife life = LifeById(a.id);
                if (life == null)
                {
                    Expect(!check, $"O12: a fixture town was lost across the save (id {a.id})");
                    continue;
                }
                int c = textiles.index;
                if (check) Expect(Near(life.stock[c], a.stockAtSave + a.units, 1e-3f), $"O12: the stock of {life.Settlement.Label} is {life.stock[c]} once its order is settled, wanted {a.stockAtSave + a.units} (saved {a.stockAtSave}, order {a.units})");
                life.stock[c] = Mathf.Max(0f, life.stock[c] + a.surplus);
                if (check) Expect(Near(life.stock[c], Mathf.Max(0f, a.stockAtSave + a.units + a.surplus), 1e-3f), $"O12: the stock of {life.Settlement.Label} is {life.stock[c]} with the surplus taken out, wanted {Mathf.Max(0f, a.stockAtSave + a.units + a.surplus)}");
            }
            acrossTowns.Clear();
        }

        private static void AfterReload()
        {
            if (!acrossSet) return;
            acrossSet = false;
            LivingWorldComponent comp = Comp;
            map = Neighbourhood.Home;
            deliverable = new List<ThingDef> { ThingDefOf.ComponentIndustrial, ThingDefOf.Cloth, ThingDefOf.MedicineHerbal, ThingDefOf.MedicineIndustrial };
            textiles = DefDatabase<CommodityDef>.GetNamedSilentFail("LW_Textiles");
            var thingsBefore = new HashSet<Thing>(Delivered());
            try
            {
                if (acrossBroken) return;
                PurchaseOrder x = PurchaseOrders.ById(savedX.id);
                if (x == null) problems.Add("purchases: O12: order X was lost across the save");
                else
                {
                    Saved now = Copy(x);
                    Expect(now.Equals(savedX) || (now.id == savedX.id && now.figure == savedX.figure && now.town == savedX.town && now.owner == savedX.owner && now.commodity == savedX.commodity && now.thing == savedX.thing
                                                  && now.count == savedX.count && now.price == savedX.price && now.expires == savedX.expires && Near(now.units, savedX.units, 1e-5f)),
                        $"O12: order X changed across the save (units {savedX.units} -> {now.units}, expires {savedX.expires} -> {now.expires}, price {savedX.price} -> {now.price}, thing {savedX.thing} -> {now.thing})");
                }
                Expect(comp.purchaseOrders.Count == savedCount, $"O12: {comp.purchaseOrders.Count} orders after the save, {savedCount} before");
                ChoiceLetter_Purchase letter = PurchaseLetters(savedY).FirstOrDefault();
                Expect(letter != null && letter.orderId == savedY, $"O12: order Y's delivery letter carries {(letter == null ? "no letter" : letter.orderId.ToString())} after the save (order {savedY})");
                PurchaseOrder y = PurchaseOrders.ById(savedY);
                Figure fy = Figures.ById(savedYFigure);
                CompSettlementLife lifeY = LifeById(savedYTown);
                FactionState fsY = comp.ExistingStateFor(comp.FactionById(savedYFaction));
                if (y == null || fy == null || lifeY == null || fsY == null || map == null)
                {
                    problems.Add($"purchases: O12: order Y, its merchant or town were lost across the save (order {y != null}, merchant {fy != null}, town {lifeY != null})");
                    return;
                }
                if (!fy.pawn.Spawned) OnMap(fy);
                if (letter != null)
                {
                    int price = y.price;
                    Silver(map, price + 7);
                    float treasury = fsY.treasury;
                    bool paid = PurchaseOrders.Accept(letter);
                    Expect(paid && Demands.ColonySilver(map) == 7 && Near(fsY.treasury, treasury + price, 1e-2f), $"O12: paying Y after the save: paid {paid}, silver left {Demands.ColonySilver(map)}, treasury {fsY.treasury - treasury:+0.##;-0.##;0} of {price}");
                    PurchaseOrders.Accept(letter);
                    Expect(Demands.ColonySilver(map) == 7 && Near(fsY.treasury, treasury + price, 1e-2f), "O12: paying Y twice after the save moved silver or the treasury again");
                    // The delivery is not a sale to be kept: what it added is taken out again.
                    lifeY.stock[textiles.index] += savedYUnits;
                    lifeY.recentTrade -= savedYUnits;
                    fsY.treasury -= price;
                }
                PurchaseOrder xAgain = PurchaseOrders.ById(savedX.id);
                CompSettlementLife lifeX = LifeById(savedX.town);
                if (xAgain != null && lifeX != null)
                {
                    float stock = lifeX.stock[textiles.index];
                    PurchaseOrders.End(xAgain, PurchaseEnd.Lapsed);
                    Expect(Near(lifeX.stock[textiles.index], stock + savedX.units, 1e-4f), $"O12: ending X after the save returned {lifeX.stock[textiles.index] - stock} of {savedX.units}");
                    PurchaseOrders.End(xAgain, PurchaseEnd.Lapsed);
                    Expect(Near(lifeX.stock[textiles.index], stock + savedX.units, 1e-4f), "O12: ending X twice returned its units twice");
                }
                Expect(comp.purchaseOrders.Count == 0, $"O12: {comp.purchaseOrders.Count} orders left after paying Y and ending X");
                TakeSurplusOut(check: true);
                Log.Message("[LivingWorld:test] purchases: the open orders and the delivery letter kept their fields across the save");
            }
            finally
            {
                Unwind(thingsBefore);
            }
        }


        /// <summary>Before the real removal prep: a delivered stack, a merchant with an open order, a live and an archived letter; the
        /// returned check runs after the prep.</summary>
        public static Func<IEnumerable<string>> RemovalFixture(List<string> bad)
        {
            var none = new List<string>();
            try
            {
                if (!Prepared() || !PurchaseOrders.Active) return () => new[] { "purchases R: fixture: no colony map, figures or active orders" };
                undo.Clear();
                usedTowns.Clear();
                relaxed.Clear();
                Fix t = PickTown(textiles, restore: false);
                Fix u = PickTown(textiles, restore: false);
                Figure m1 = t == null ? null : Merchant(t), m2 = u == null ? null : Merchant(u);
                if (m1 == null || m2 == null) return () => new[] { "purchases R: fixture: no towns and merchants" };
                Action unrelax = CommissionChecks.Relax(t.Faction), unrelax2 = CommissionChecks.Relax(u.Faction);
                made.Clear();
                // A delivered stack: the first order, paid.
                OnMap(m1);
                float wasT = Stock(t, textiles), wasU = Stock(u, textiles);
                Surplus(t, textiles);
                PurchaseQuote q1 = PurchaseOrders.Quote(t.life, textiles, t.Tech);
                PurchaseOrder o1 = q1.Ok ? PurchaseOrders.Place(m1.id, textiles, q1.price, map) : null;
                ChoiceLetter_Purchase l1 = o1 == null ? null : Visit(m1, t, o1);
                if (l1 == null) return () => new[] { "purchases R: fixture: no first order or letter" };
                (float units1, int price1, ThingDef def) = (o1.units, o1.price, o1.thing);
                float recent = t.life.recentTrade, treasury = t.fs.treasury;
                Silver(map, price1);
                List<Thing> before = ThingsOf(def);
                bool paid = PurchaseOrders.Accept(l1);
                undo.ForEach(a => a());
                undo.Clear();
                List<Thing> delivered = ThingsOf(def).Except(before).ToList();
                Leave(m1);
                // An open order with a live letter and an archived one.
                OnMap(m2);
                Surplus(u, textiles);
                PurchaseQuote q2 = PurchaseOrders.Quote(u.life, textiles, u.Tech);
                PurchaseOrder o2 = q2.Ok ? PurchaseOrders.Place(m2.id, textiles, q2.price, map) : null;
                ChoiceLetter_Purchase live = o2 == null ? null : Visit(m2, u, o2);
                if (live == null) return () => new[] { "purchases R: fixture: no second order or letter" };
                var archived = (ChoiceLetter_Purchase)LetterMaker.MakeLetter(LWPurchaseDefOf.LW_Purchase);
                archived.orderId = o2.id;
                archived.figureId = m2.id;
                archived.Label = "archived";
                archived.Text = "archived";
                Find.Archive.Add(archived);
                float afterPlacing = Stock(u, textiles), units2 = o2.units;
                Pawn merchant = m2.pawn;
                placedPawns.Clear();
                made.Clear();
                Log.Message($"[LivingWorld:test] purchases R: fixture ready (delivered {delivered.Count} stack, open order {o2.id}, a live and an archived letter, merchant on the map {merchant.Spawned})");
                if (!paid || delivered.Count != 1) return () => new[] { $"purchases R: fixture: the first order was {(paid ? "paid" : "not paid")} with {delivered.Count} new stacks" };
                return () =>
                {
                    var problemsR = new List<string>();
                    try
                    {
                        void ExpectR(bool ok, string what)
                        {
                            if (!ok) problemsR.Add("purchases R: " + what);
                        }
                        ExpectR(Comp.purchaseOrders.Count == 0, $"{Comp.purchaseOrders.Count} orders are open after the preparation");
                        ExpectR(Near(Stock(u, textiles), afterPlacing + units2, 1e-4f), $"the town's stock rose by {Stock(u, textiles) - afterPlacing} of {units2} after the preparation");
                        ExpectR(!Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_Purchase>().Any(), "a purchase letter is still in the stack");
                        ExpectR(!Find.Archive.ArchivablesListForReading.OfType<ChoiceLetter_Purchase>().Any(), "a purchase letter is still in the archive");
                        ExpectR(!PurchaseOrders.Gizmos(merchant).Any(), "the merchant still has an order command");
                        ExpectR(delivered.All(d => d.Spawned && !d.Destroyed), "the delivered stack is gone");
                        // What the fixture added to the markets is put back (the surplus too); the stack and the merchant stay in the save.
                        t.life.recentTrade = recent;
                        t.fs.treasury = treasury;
                        t.life.stock[textiles.index] = wasT;
                        u.life.stock[textiles.index] = wasU;
                    }
                    finally
                    {
                        unrelax();
                        unrelax2();
                    }
                    Log.Message($"[LivingWorld:test] purchases R: checked after the preparation, {problemsR.Count} problems");
                    return problemsR;
                };
            }
            catch (Exception e)
            {
                bad.Add($"purchases R: {e.GetType().Name}: {e.Message}");
                return () => none;
            }
        }
    }
}
