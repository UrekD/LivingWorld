using System;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI.Group;

namespace LivingWorld.Testing;

public static partial class PrisonerChecks
{
    [HarmonyPatch(typeof(PrisonerChecks), nameof(Register))]
    private static class AuditK
    {
        private static float funded;
        private static int waiting, first, second, cause, bounty, kin, orphan, caravan, town, count;

        private static void Postfix()
        {
            if (AutoTest.Plan != "prisoners") return;
            Log.Message("[LivingWorld:test] auditK registered K1-K5 expected=5");
            // The b21 fixture removes every bounty outside its own roster in BClean.
            // Isolate its roster so the real earned bounty reaches Scribe.
            int b21 = AutoTest.BeforeSave.IndexOf(BountyBeforeSave);
            AutoTest.BeforeSave[b21] = () =>
            {
                var list = LivingWorldComponent.Instance.bounties;
                var earned = list.FirstOrDefault(b => b.id == bounty);
                if (earned != null) list.Remove(earned);
                try { BountyBeforeSave(); }
                finally { if (earned != null) list.Add(earned); }
            };
            AutoTest.BeforeSave.Insert(0, Capture);
            AutoTest.AfterReload.Add(Reload);
            AutoTest.Checks.Add(() => AuditCount("K", count, 5));
        }

        private static void Capture()
        {
            var comp = LivingWorldComponent.Instance;
            DX x = DFixture(comp, Neighbourhood.Home);
            if (x == null) { FixtureSkip("K1", "no two-town faction"); return; }
            var old = (Bounties.TestNoHome, LivingWorldMod.Stored.bounties, comp.lastBountyTick, Tuning.T.warDeadMaxOpen);
            War war = null;
            PendingRevenge scheduled = null;
            Rand.PushState(485);
            try
            {
                LivingWorldMod.Stored.bounties = Bounties.TestNoHome = true;
                Tuning.T.warDeadMaxOpen = 2;
                Faction poster = comp.factionStates.Select(s => s.faction).First(p => p is { defeated: false } && p != x.f &&
                    FactionState.IsSimulated(p) && !p.HostileTo(Faction.OfPlayer));
                war = new War { id = comp.NextId(), factionA = poster.loadID, factionB = x.f.loadID };
                comp.wars.Add(war);
                var a = DW(x);
                var b = DW(x);
                var payer = comp.ExistingStateFor(poster);
                funded = payer.treasury;
                DExpect("K1", funded >= 150, "poster cannot fund the fixture");
                var due = Bounties.Post(a, poster, 150);
                DExpect("K1", payer.treasury == funded - 150, "missing reserve debit");
                bounty = due.id;
                foreach (var w in new[] { a, b })
                {
                    w.pawn.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Prisoner);
                    w.pawn.Kill(null);
                    DExpect("K1", w.status == FigureStatus.Dead && WarDead.For(w.pawn)?.captive == true, "stale captured status after death");
                }
                var ra = WarDead.For(a.pawn);
                var rb = WarDead.For(b.pawn);
                if (ra == null || rb == null) { FixtureSkip("K2", "missing intact bodies"); return; }
                Prune(comp, a, b);
                Prisoners.DailyCheck(comp);
                WarDead.DailyCheck(comp);
                DExpect("K1", due.phase == BountyPhase.Due, "no earned bounty");
                scheduled = comp.revenge.SingleOrDefault();
                if (scheduled == null) { FixtureSkip("K2", "no scheduled cause"); return; }
                cause = scheduled.causeId;
                // Reverse prisoner sweep visits b first. The other death cannot own the same vendetta.
                DExpect("K2", ra.vendettaCause < 0 && rb.vendettaCause == cause, "both bodies linked to one cause");
                var car = DCar(x, x.t.Tile);
                DCarry(ra, car);
                DCarry(rb, car);
                caravan = car.ID;
                town = x.t.ID;
                x.caravans.Remove(car);
                first = DSaveBody(x, a, ra).Id;
                second = DSaveBody(x, b, rb).Id;

                // A separate death still awaits its first prisoner sweep when Scribe runs.
                var pending = DW(x);
                pending.pawn.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Prisoner);
                pending.pawn.Kill(null);
                Prune(comp, a, pending);
                waiting = pending.id;
                x.recordsBefore.Add(Prisoners.RecordOf(pending.pawn));
                x.pawns.Remove(pending.pawn);
                x.figuresBefore.Add(pending);
                x.figureFields[pending] = HValueFields(pending);
            }
            finally
            {
                if (war != null) comp.wars.Remove(war);
                (Bounties.TestNoHome, LivingWorldMod.Stored.bounties, comp.lastBountyTick, Tuning.T.warDeadMaxOpen) = old;
                DClean(x, "K1");
                DRestoreWorld(x);
                comp.warDead.AddRange(x.kept);
                // DClean restores all faction balances. Carry the real debit with the saved reserve.
                if (comp.bounties.FirstOrDefault(b => b.id == bounty) is Bounty kept)
                    comp.ExistingStateFor(comp.FactionById(kept.posterId)).treasury -= kept.reward;
                if (scheduled != null) comp.revenge.Add(scheduled);
                Rand.PopState();
            }
            orphan = comp.NextId();
            kin = comp.NextId();
            comp.figures.Add(new Figure { id = orphan, status = FigureStatus.Captured, name = "Missing" });
            comp.figures.Add(new Figure { id = kin, role = FigureRole.Kin, homeId = 987654, homeName = "Lost", name = "Parent" });
        }

        private static void Prune(LivingWorldComponent comp, Figure a, Figure b)
        {
            var roster = comp.figures;
            try
            {
                a.deeds.Clear();
                b.deeds.Clear();
                comp.figures = new() { a, b, new Figure { id = comp.NextId(), status = FigureStatus.Gone } };
                while (comp.figures.Count <= Figures.MaxFigures)
                    comp.figures.Add(new Figure { id = comp.NextId(), status = FigureStatus.Active, visits = 100 });
                AccessTools.Method(typeof(Figures), "PruneOld").Invoke(null, new object[] { comp });
                DExpect("K1", comp.figures.Count == Figures.MaxFigures - 1 && comp.figures.Contains(a) &&
                    comp.figures.Contains(b) && comp.figures.All(f => f.status != FigureStatus.Gone),
                    "prune discarded protected figure or failed to exercise both passes");
            }
            finally { comp.figures = roster; Figures.ResetCache(); }
        }

        private static void Reload()
        {
            var comp = LivingWorldComponent.Instance;
            var car = Find.WorldObjects.Caravans.FirstOrDefault(c => c.ID == caravan);
            var bodies = comp.warDead.Where(r => r.id == first || r.id == second).OrderBy(r => r.id).ToArray();
            var present = NoticesChecks.SnapshotTributePresentation();
            var armed = WarDead.Armed;
            var map = Neighbourhood.Home;
            var falling = map.listerThings.AllThings.OfType<Skyfaller>().ToHashSet();
            var payment = (Bounties.LastPayment, Bounties.StatPaid);
            var pending = Figures.ById(waiting);
            var claim = comp.bounties.FirstOrDefault(b => b.id == bounty);
            var poster = claim == null ? null : comp.FactionById(claim.posterId);
            var payer = comp.ExistingStateFor(poster);
            var relations = poster == null ? Array.Empty<FactionRelation>() :
                new[] { poster.RelationWith(Faction.OfPlayer), Faction.OfPlayer.RelationWith(poster) };
            var saved = relations.Select(r => (r, r.kind, r.baseGoodwill)).ToArray();
            var before = comp.chronicle.Snapshot();
            var home = LivingWorldComponent.WorldObjectById(town) as Settlement;
            var life = home?.GetComponent<CompSettlementLife>();
            float fame = life?.fame ?? 0;
            Rand.PushState(486);
            try
            {
                WarDead.Armed = true;
                if (typeof(LivingWorldComponent).GetMethod("RepairFactionStates",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance) == null)
                    Log.Message("[LivingWorld:test] auditK K1 SKIP post-Scribe links pending batch B");
                else
                    DExpect("K1", Figures.ById(orphan)?.status == FigureStatus.Gone &&
                        Figures.ById(kin) is { homeId: -1, homeName: "Lost" }, "legacy links not repaired at load");
                DExpect("K1", pending is { status: FigureStatus.Dead, pawn.Dead: true } &&
                    Prisoners.RecordOf(pending.pawn)?.diedCaptive == true, "unswept death lost across reload");
                var due = comp.bounties.FirstOrDefault(b => b.id == bounty);
                DExpect("K1", bodies.Length == 2 && bodies.All(r => Figures.ById(r.figureId) is { status: FigureStatus.Dead } f &&
                    f.pawn != null && f.pawn == r.pawn), "body lost its dead figure across reload");
                DExpect("K1", due is { phase: BountyPhase.Due, reward: 150 } && payer?.treasury == funded - 150,
                    $"bounty after load, phase {due?.phase} treasury {payer?.treasury}/{funded - 150}");
                for (int i = 0; i < 2; i++)
                {
                    bool paid = due != null && Bounties.TryPay(due);
                    var pods = AuditHChecks.PodSilver(map, falling);
                    DExpect("K1", paid == (i == 0) && !comp.bounties.Contains(due) && payer?.treasury == funded - 150 &&
                        pods.SequenceEqual(new[] { 150 }), $"claim {i} pods={string.Join(",", pods)} treasury={payer?.treasury}");
                }
                count++;
                bool Pending() => comp.revenge.Any(v => v.causeId == cause);
                DExpect("K2", car != null && bodies.Length == 2 && Pending() && WarDead.Return(first, car, home) &&
                    Pending() && WarDead.Return(second, car, home) && !Pending() && !WarDead.Return(second, car, home),
                    "wrong handback cancelled the vendetta or correct handback failed");
                count++;
            }
            finally
            {
                WarDead.Armed = armed;
                foreach (var v in saved) { v.r.kind = v.kind; v.r.baseGoodwill = v.baseGoodwill; }
                if (payer != null) payer.treasury = funded;
                if (pending != null) { comp.figures.Remove(pending); HDropPawn(pending.pawn); }
                (Bounties.LastPayment, Bounties.StatPaid) = payment;
                foreach (var pod in map.listerThings.AllThings.OfType<Skyfaller>().Except(falling).ToArray()) pod.Destroy();
                if (life != null) life.fame = fame;
                comp.chronicle.Restore(before);
                comp.figures.RemoveAll(f => f.id == kin || f.id == orphan || bodies.Any(r => r.figureId == f.id));
                comp.revenge.RemoveAll(v => cause > 0 && v.causeId == cause);
                comp.bounties.RemoveAll(b => b.id == bounty);
                comp.warDead.RemoveAll(r => bodies.Contains(r));
                if (car != null) RoadChecks.DisposeCaravan(car);
                foreach (var r in bodies) HDropPawn(r.pawn);
                Figures.ResetCache();
                present();
                Rand.PopState();
            }
            DX x = DFixture(comp, Neighbourhood.Home);
            if (x == null) { FixtureSkip("K3", "no two-town faction"); return; }
            try
            {
                DCase(x, "K1", () =>
                {
                    var w = DW(x);
                    string oldName = x.t.Name;
                    try
                    {
                        x.t.SetFaction(x.u.Faction);
                        x.t.Name = "New owner";
                        w.pawn.Kill(null);
                        DExpect("K1", WarDead.For(w.pawn)?.homeName == w.homeName && w.homeName != x.t.Label,
                            "renamed captor replaced historical home");
                    }
                    finally { x.t.Name = oldName; }
                });
                DCase(x, "K3", () =>
                {
                    var parent = DW(x, FigureRole.Kin, spawn: false);
                    int seed = 0;
                    while (Rand.ChanceSeeded(0.4f, seed)) seed++;
                    Rand.PushState(seed);
                    try { Kin.Notify_HomeRazed(x.t); }
                    finally { Rand.PopState(); }
                    DExpect("K3", parent.Alive && parent.homeId != x.t.ID && parent.homeId >= 0, "parent stranded at spawned ruin");
                });
                count++;
                foreach (bool lord in new[] { true, false }) DCase(x, "K4", () => Refuge(x, lord));
                count++;
                DCase(x, "K5", () => Freed(x));
                count++;
            }
            finally { DRestoreWorld(x); }
        }

        private static void Refuge(DX x, bool group)
        {
            DStance(x.f, 0, false);
            var near = Bridge.NearestSettlement(x.f, x.map.Tile);
            Settlement far = near == x.t ? x.t2 : x.t;
            var p = DSpawn(x, DFresh(x, x.f, 25));
            // The visit hook may replace a starting pawn with a notable. Add the actual asker
            // after the lord is established, so this is a real eligible refugee in both cases.
            Lord lord = null;
            if (group)
            {
                lord = LordMaker.MakeNewLord(x.f, new LordJob_VisitColony(x.f, x.map.Center), x.map);
                lord.AddPawn(p);
                var ctx = Bridge.ContextOf(lord);
                if (ctx == null)
                {
                    ctx = new IncidentContext { id = x.comp.NextId(), kind = ContextKind.Visit, lordId = lord.loadID, factionId = x.f.loadID };
                    x.comp.contexts.Add(ctx);
                }
                ctx.originId = far.ID;
                ctx.originName = far.Label;
            }
            var force = Kin.TestAlways;
            try
            {
                DExpect("K4", p.GetLord() == lord && p.Spawned && Figures.Of(p) == null, "asker not in the intended group");
                Kin.TestAlways = true;
                VisitorPleas.Accept(new ChoiceLetter_VisitorPlea { kind = PleaKind.Refuge, faction = x.f, asker = p, homeId = far.ID, map = x.map });
                DExpect("K4", Roots.Of(p)?.settlementId == far.ID && x.comp.figures.Any(f => f.kinOfId == p.thingIDNumber && f.homeId == far.ID),
                    $"refugee or parent lost home (lord={group}, root={Roots.Of(p)?.settlementId}, expected={far.ID})");
            }
            finally
            {
                Kin.TestAlways = force;
                x.comp.roots.RemoveAll(r => r.pawn == p);
                if (lord != null) x.comp.contexts.RemoveAll(c => c.lordId == lord.loadID);
                if (lord != null && x.map.lordManager.lords.Contains(lord)) x.map.lordManager.RemoveLord(lord);
            }
        }

        private static void Freed(DX x)
        {
            DStance(x.f, 0, false);
            Figure guest = DW(x, FigureRole.Freed, spawn: false);
            Pawn stand = DFresh(x, x.f);
            var cell = GenRadial.RadialCellsAround(x.map.Center, 12, true).First(c =>
                c.Standable(x.map) && !c.Fogged(x.map) && c.GetItemCount(x.map) == 0 && c.GetEdifice(x.map) == null);
            GenSpawn.Spawn(stand, cell, x.map);
            var lord = LordMaker.MakeNewLord(x.f, new LordJob_VisitColony(x.f, x.map.Center), x.map, new[] { stand });
            bool force = Figures.TestForceFreed;
            try
            {
                Figures.TestForceFreed = true;
                using var drop = new PackedDrop(x.map, cell);
                int before = drop.Silver;
                bool visited = (bool)AccessTools.Method(typeof(Figures), "FreedReturns").Invoke(null, new object[] { lord, x.t });
                DExpect("K5", visited && guest.pawn.Spawned && drop.failures == 1, "visit or partial merge missing");
                DExpect("K5", before == drop.Silver && DNewLetters(x).Any(l => DText(l).Contains("came to visit")), "undelivered gift announced or partly paid");
            }
            finally
            {
                Figures.TestForceFreed = force;
                if (x.map.lordManager.lords.Contains(lord)) x.map.lordManager.RemoveLord(lord);
            }
        }
    }
}
