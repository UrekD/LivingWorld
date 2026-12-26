using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>
    /// A full roster forgets its least remarkable figure, never one who holds an open order (P1-P4): the order, its reserve and the merchant stay,
    /// nothing is said; when every candidate holds an order the roster runs over for now; a figure who left already took their order with them.
    /// Every case must run to its end: one that finds no fixture is a problem, and the cases completed are counted against <see cref="PruneTotal"/>.
    /// </summary>
    public static partial class CommissionChecks
    {
        private const int PruneTotal = 4;
        private static int pruneCases;

        private static void PruneCases(LivingWorldComponent comp, Map map, FactionState fs, Settlement home)
        {
            pruneCases = 0;
            float treasury0 = fs.treasury;
            List<Figure> saved = comp.figures;
            try
            {
                PruneCase("P1", () => PruneOne(comp, fs, home, map));
                PruneCase("P2", () => PruneTwo(comp, fs, home, map));
                PruneCase("P3", () => PruneAllOrders(comp, fs, home, map));
                PruneCase("P4", () => PruneLeft(comp, fs, home, map));
            }
            finally
            {
                comp.figures = saved;
                Figures.ResetCache();
                fs.treasury = treasury0;
            }
            Expect(pruneCases == PruneTotal, $"prune: {pruneCases} of {PruneTotal} cases completed");
        }

        private static void PruneCase(string name, Func<bool> body)
        {
            try
            {
                if (body()) pruneCases++;
            }
            catch (Exception e)
            {
                problems.Add($"commissions: prune: {name}: {e}");
            }
        }

        private static Figure Filler(LivingWorldComponent comp, int visits = 100) =>
            new Figure { id = comp.NextId(), role = FigureRole.Traveller, status = FigureStatus.Active, name = "filler", visits = visits };

        /// <summary>The roster is these figures, then fillers to the limit; a newcomer's registration then has to forget one. Returns the newcomer (null: none registered).</summary>
        private static Figure RegisterIntoFull(LivingWorldComponent comp, FactionState fs, Settlement home, List<Figure> head)
        {
            var crowd = new List<Figure>(head);
            while (crowd.Count < Figures.MaxFigures) crowd.Add(Filler(comp));
            comp.figures = crowd;
            Figures.ResetCache();
            Pawn extra = NewPawn(fs.faction);
            Find.WorldPawns.PassToWorld(extra);
            return Figures.Register(extra, FigureRole.Traveller, home);
        }

        private static bool PruneSkip(string name, string reason)
        {
            Log.Message($"[LivingWorld:test] commissions: SKIP prune {name}: {reason}");
            return false;
        }

        /// <summary>A merchant with an order open (taken through the real path), alone at the lowest score.</summary>
        private static Figure PruneMerchant(LivingWorldComponent comp, FactionState fs, Settlement home, Map map, string name)
        {
            Figure m = NewMerchant(fs.faction, home);
            if (m == null || Take(m, fs, home, map, name) <= 0 || m.commissionDef == null) return null;
            m.visits = 1;
            return m;
        }

        private static bool PruneOne(LivingWorldComponent comp, FactionState fs, Settlement home, Map map)
        {
            Figure m = PruneMerchant(comp, fs, home, map, "P1");
            if (m == null) return PruneSkip("P1", "no merchant could take an order");
            List<Figure> saved = comp.figures;
            ThingDef def = m.commissionDef;
            int id = m.commissionId, price = m.commissionPrice;
            float treasury = fs.treasury;
            try
            {
                using var scope = new MessageScope();
                Figure added = RegisterIntoFull(comp, fs, home, new List<Figure> { m });
                Expect(added != null, "P1: the newcomer was not registered");
                Expect(comp.figures.Contains(m), "P1: the full roster forgot the merchant who holds an open order");
                Expect(m.commissionDef == def && m.commissionId == id && m.commissionPrice == price, "P1: the merchant's order changed");
                Expect(fs.treasury == treasury, $"P1: the treasury moved {treasury} -> {fs.treasury} (the reserve was refunded)");
                Expect(scope.Seen.Count == 0, $"P1: pruning said something: {Describe(scope.Seen)}");
            }
            finally
            {
                comp.figures = saved;
                Figures.ResetCache();
                m.ClearCommission();
            }
            return true;
        }

        private static bool PruneTwo(LivingWorldComponent comp, FactionState fs, Settlement home, Map map)
        {
            Figure holder = PruneMerchant(comp, fs, home, map, "P2");
            Figure free = NewMerchant(fs.faction, home);
            if (holder == null || free == null) return PruneSkip("P2", "no merchant could take an order");
            free.visits = 1;
            List<Figure> saved = comp.figures;
            try
            {
                // The holder is first in the list: on a tie it is the one forgotten, unless it is kept.
                RegisterIntoFull(comp, fs, home, new List<Figure> { holder, free });
                Expect(comp.figures.Contains(holder) && holder.commissionDef != null, "P2: the merchant with the order was forgotten");
                Expect(!comp.figures.Contains(free), "P2: the merchant without an order was kept");
            }
            finally
            {
                comp.figures = saved;
                Figures.ResetCache();
                holder.ClearCommission();
            }
            return true;
        }

        private static bool PruneAllOrders(LivingWorldComponent comp, FactionState fs, Settlement home, Map map)
        {
            // The town's price factors are world state: a commodity only prices above the "worth selling" line on some worlds.
            // P3 prunes every open order regardless of price, so it establishes its own good rather than depending on the world's prices.
            ThingDef def;
            Commissions.TestAlways = true;
            try { def = Commissions.PickGood(home.GetComponent<CompSettlementLife>())?.thing; }
            finally { Commissions.TestAlways = false; }
            if (def == null) return PruneSkip("P3", "the town has no commodity at all to prune");
            List<Figure> saved = comp.figures;
            try
            {
                var crowd = new List<Figure>();
                while (crowd.Count < Figures.MaxFigures)
                {
                    Figure f = Filler(comp, 1);
                    f.commissionDef = def;
                    f.commissionCount = 1;
                    crowd.Add(f);
                }
                Figure added = RegisterIntoFull(comp, fs, home, crowd);
                Expect(added != null && comp.figures.Count == Figures.MaxFigures + 1, $"P3: the roster holds {comp.figures.Count} after a registration into a full roster of orders");
                Expect(crowd.All(f => f.commissionDef == def && comp.figures.Contains(f)), "P3: an order or its merchant was lost");
                // The roster is back at the limit (one order's merchant removed here) with the newcomer on it, who outranks the fillers (visits 100 against 1; a fresh
                // figure scores 0 and would be the lowest). One order ends: the next registration forgets that merchant alone, and the newcomer stays.
                added.visits = 100;
                comp.figures.Remove(crowd[11]);
                Figure ended = crowd[10];
                ended.ClearCommission();
                Pawn extra = NewPawn(fs.faction);
                Find.WorldPawns.PassToWorld(extra);
                Figure next = Figures.Register(extra, FigureRole.Traveller, home);
                Expect(next != null && !comp.figures.Contains(ended), "P3: the merchant whose order ended was not forgotten");
                Expect(comp.figures.Contains(added), "P3: the newcomer (the higher score) was forgotten instead of the merchant whose order ended");
                Expect(comp.figures.Count(f => f.commissionDef != null) == Figures.MaxFigures - 2 && comp.figures.Count == Figures.MaxFigures, $"P3: the roster holds {comp.figures.Count} with {comp.figures.Count(f => f.commissionDef != null)} orders");
            }
            finally
            {
                comp.figures = saved;
                Figures.ResetCache();
            }
            return true;
        }

        /// <summary>A funded order survives both passes until it can be refunded. Joining normally ends it first.</summary>
        private static bool PruneLeft(LivingWorldComponent comp, FactionState fs, Settlement home, Map map)
        {
            Figure m = PruneMerchant(comp, fs, home, map, "P4");
            if (m == null) return PruneSkip("P4", "no merchant could take an order");
            var saved = comp.figures;
            float treasury = fs.treasury;
            int price = m.commissionPrice;
            try
            {
                m.status = FigureStatus.Joined;
                RegisterIntoFull(comp, fs, home, new List<Figure> { m });
                Expect(comp.figures.Contains(m) && m.commissionPrice == price && fs.treasury == treasury,
                    "P4: pruning lost a still-funded joined merchant");
                Commissions.DailyCheck(comp);
                Commissions.DailyCheck(comp);
                Expect(m.commissionDef == null && fs.treasury == treasury + price, "P4: stale reserve not refunded exactly once");
                RegisterIntoFull(comp, fs, home, new List<Figure> { m });
                Expect(!comp.figures.Contains(m) && fs.treasury == treasury + price, "P4: settled figure survived prune or paid twice");

                comp.figures = saved;
                Figures.ResetCache();
                var joined = PruneMerchant(comp, fs, home, map, "P4 join");
                if (joined == null) return PruneSkip("P4", "second order missing");
                joined.pawn.SetFaction(Faction.OfPlayer);
                Expect(joined.status == FigureStatus.Joined && joined.commissionPrice == 0 && fs.treasury == Rich,
                    "P4: join did not return the reserve");
                RegisterIntoFull(comp, fs, home, new List<Figure> { joined });
                Expect(!comp.figures.Contains(joined) && fs.treasury == Rich, "P4: join and prune moved silver twice");
                if (Find.WorldPawns.Contains(joined.pawn)) Find.WorldPawns.RemoveAndDiscardPawnViaGC(joined.pawn);
            }
            finally
            {
                comp.figures = saved;
                Figures.ResetCache();
            }
            return true;
        }
    }
}
