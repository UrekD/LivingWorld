using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>What an open matter is about (the tie-break after the sort tick, in this order). Never saved.</summary>
    public enum MatterKind : byte { Siege, Commission, Aid, Road, WarRequest, Hire, Envoy, Feud, Tribute, Purchase, Hostage }

    /// <summary>One line of the Region page's open matters: resolved text, the tick it is sorted by, and where a click goes. Never saved.</summary>
    public sealed class Matter
    {
        public MatterKind kind;
        /// <summary>Tie-breakers after the sort tick and the kind (a war request: target, asker, list index; else the id and zeros).</summary>
        public int sortId, sortId2, sortId3;
        /// <summary>Siege rows only.</summary>
        public SiegeState siege;
        /// <summary>The first line, and the second (null: none; for a siege the state in words and the caravan clause), resolved when the list was built.</summary>
        public string what, due;
        /// <summary>The sort tick (absolute game ticks); -1: none (sorts last).</summary>
        public int dueTick = -1;
        public bool urgent;
        /// <summary>Where a click goes; invalid when the thing it names is gone.</summary>
        public GlobalTargetInfo target;
    }

    /// <summary>
    /// Everything the colony has on its plate, derived from the authoritative records each time it is asked: nothing is stored, nothing is written, nothing dismisses a
    /// matter (specs/legibility.md, Q1). Reads only: no state is made, no number drawn, no id taken.
    /// </summary>
    public static class OpenMatters
    {
        /// <summary>The matters at tick <paramref name="now"/>, soonest first (no sort tick last); empty for a game prepared for removal. A new list each call; the page caps it.</summary>
        public static List<Matter> Build(int now)
        {
            var list = new List<Matter>();
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp == null || comp.preparedForRemoval) return list;
            AddSieges(list, now);
            AddCommissions(list, comp, now);
            AddPurchases(list, comp, now);
            AddAid(list, comp, now);
            AddRoad(list, now);
            AddWarRequests(list, comp, now);
            AddHires(list, comp, now);
            AddEnvoys(list, now);
            AddFeuds(list, comp);
            AddTributes(list, comp, now);
            AddHostages(list, comp, now);
            list.Sort(Compare);
            return list;
        }

        /// <summary>The thing a click would jump to still exists.</summary>
        internal static bool Alive(GlobalTargetInfo t) => t.HasWorldObject ? !t.WorldObject.Destroyed : t.HasThing && !t.Thing.Destroyed;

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

        private static void AddSieges(List<Matter> list, int now)
        {
            for (int i = 0; i < WorldParty.All.Count; i++)
            {
                WorldParty band = WorldParty.All[i];
                if (band.Destroyed || band.kind != LWPartyDefOf.LW_WarBand || band.phase != PartyPhase.Outbound || band.Destination is not Settlement town
                    || !Sieges.Relevant(town, band) || HiredBands.ContractOf(band) != null) continue;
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

        /// <summary>The caravan clause of a siege row: null with no home to send one from; a verdict while marching or camped, none while waiting.</summary>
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
                string what = "LW_Matter_Commission".Translate(f.name.Named("NAME"), TownLabel(f.homeId, f.homeName).Named("HOME"), f.commissionCount.Named("COUNT"), f.commissionDef.label.Named("THING"),
                    f.commissionPrice.Named("PRICE")).Resolve();
                Map map = f.pawn?.MapHeld ?? Neighbourhood.Home;
                if (map != null) what += "LW_Matter_OnHand".Translate(Commissions.CountOn(map, f.commissionDef)).Resolve();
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
                GlobalTargetInfo target = f.pawn != null && f.pawn.Spawned ? new GlobalTargetInfo(f.pawn) : TownTarget(f.homeId);
                Add(list, now, MatterKind.Commission, f.id, what, tick, due, target, urgent: now > lapse);
            }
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
                if (r.done) continue;
                string what = "LW_Matter_Aid".Translate(TownLabel(r.settlementId, r.settlementName).Named("TOWN"), r.commodity.label.Named("COMMODITY"),
                    Mathf.RoundToInt(r.wanted - r.delivered).Named("SILVER")).Resolve();
                Add(list, now, MatterKind.Aid, r.id, what, r.deadlineTicks, LeftLine(r.deadlineTicks, now), TownTarget(r.settlementId), urgent: r.deadlineTicks < now);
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
                string what = "LW_Matter_Hire".Translate((comp.FactionById(c.hirerId)?.Name ?? c.hirerName ?? "?").Named("HIRER"), Mathf.RoundToInt(c.sentStrength).Named("STRENGTH"),
                    TownLabel(c.sourceId, c.sourceName).Named("SOURCE"), TownLabel(c.targetId, c.targetName).Named("TARGET")).Resolve();
                int tick = band == null ? -1 : now + band.TicksToArrive();
                string due = band == null ? null : "LW_Matter_Arrives".Translate(Left(tick - now)).Resolve();
                GlobalTargetInfo target = band != null ? new GlobalTargetInfo(band) : TownTarget(c.targetId);
                Add(list, now, MatterKind.Hire, c.id, what, tick, due, target);
            }
        }

        private static void AddEnvoys(List<Matter> list, int now)
        {
            for (int i = 0; i < WorldParty.All.Count; i++)
            {
                WorldParty p = WorldParty.All[i];
                if (p.Destroyed || p.kind != LWPartyDefOf.LW_Envoy || p.Faction != Faction.OfPlayer) continue;
                Add(list, now, MatterKind.Envoy, p.ID, PlayerDiplomacy.EnvoyStatus(p), now + p.TicksToArrive(), null, new GlobalTargetInfo(p));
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
                    Add(list, now, MatterKind.Tribute, r.id, "LW_Matter_Tribute".Translate(town.Label.Named("TOWN")).Resolve(), tick, "LW_Matter_PaysIn".Translate(CountLabel.Days(days)).Resolve(), new GlobalTargetInfo(town));
                }
            }
        }

        // ---- Hostages ----------------------------------------------------------------------------------------------

        /// <summary>The hostage that counts for each faction: their town's war bands go elsewhere (when another town can send them), and when their people may come for them.</summary>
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
