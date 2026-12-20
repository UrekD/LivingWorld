using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    internal static class TributaryHistory
    {
        internal static Command_Action Command(Settlement town)
        {
            if (Read(town) == null || Find.WindowStack is not { } stack) return null;
            Game game = Current.Game;
            World world = game.World;
            if (world.UI?.selector is not { NumSelectedObjects: <= 1 }) return null;
            int revision = LivingWorldMod.RemovalRevision;
            return new Command_Action
            {
                defaultLabel = "LW_Stewardship".Translate(),
                defaultDesc = "LW_Stewardship_Desc".Translate(),
                icon = LWIcons.Stewardship,
                groupable = false,
                action = () =>
                {
                    if (Current.Game != game || game.World != world || LivingWorldMod.RemovalRevision != revision
                        || Find.WindowStack != stack || world.UI?.selector?.SingleSelectedObject != town) return;
                    if (Read(town) is { } record)
                        stack.Add(new Dialog_MessageBox(TextFor(record), title: "LW_Stewardship_Title".Translate(town.Label))
                        {
                            soundAppear = null,
                            soundClose = null,
                        });
                }
            };
        }

        internal static TributaryRecord Read(Settlement town)
        {
            var comp = TraceContext.Live;
            if (comp?.tributaries is not { Count: > 0 } records || LivingWorldMod.PreparingForRemoval || town is not { Destroyed: false }
                || comp.world.worldObjects?.Contains(town) != true) return null;
            Faction owner = town.Faction;
            int now = SimClock.Now;
            var record = Select(town.ID, owner?.loadID ?? -1, now, records);
            return record?.state == TributaryState.Held
                && (comp.world.factionManager == null || comp.FactionById(record.clientFactionId) != owner || !Tributaries.LiveClientOwns(owner, town))
                ? Select(town.ID, -1, now, records) : record;
        }

        private static TributaryRecord Select(int townId, int clientId, int now, IEnumerable<TributaryRecord> records)
        {
            TributaryRecord ended = null;
            foreach (var r in records)
            {
                if (r == null || r.settlementId != townId || r.heldSinceTicks < 0 || r.heldSinceTicks > now) continue;
                if (r.state == TributaryState.Held && clientId >= 0 && r.clientFactionId == clientId) return r;
                if (r.state is not (TributaryState.Released or TributaryState.Revolted or TributaryState.Lost)
                    || r.endedTicks < r.heldSinceTicks || r.endedTicks > now) continue;
                if (ended == null || r.endedTicks > ended.endedTicks || r.endedTicks == ended.endedTicks && r.id > ended.id)
                    ended = r;
            }
            return ended;
        }

        internal static string TextFor(TributaryRecord r)
        {
            int now = SimClock.Now;
            int end = r.state == TributaryState.Held ? now : r.endedTicks;
            long offset = (long)SimClock.TicksAbs - now;
            string Date(int tick) => GenDate.DateFullStringAt(offset + tick, Vector2.zero);
            bool InTenure(int tick, int through) => tick >= r.heldSinceTicks && tick <= through;
            string heading = r.state == TributaryState.Held ? "LW_Stewardship_Held" : "LW_Stewardship_Former";
            string status = r.state == TributaryState.Held
                ? "LW_Stewardship_Levy".Translate(Tributaries.RateLabel(r.rate).CapitalizeFirst()).Resolve()
                : ("LW_Stewardship_" + r.state).Translate(Date(end)).Resolve();
            int paymentEnd = r.state == TributaryState.Released ? now : end;
            var care = (tick: -1, key: "");
            void Consider(int tick, string key)
            {
                if (tick > care.tick && InTenure(tick, end)) care = (tick, key);
            }
            Consider(r.lastGiftTick, "LW_Stewardship_Gift");
            Consider(Tributaries.StoodAsideTick(r), "LW_Stewardship_StoodAside");
            Consider(r.lastWarningTick, "LW_Stewardship_Warning");
            return heading.Translate(Date(r.heldSinceTicks), 1 + (end - r.heldSinceTicks) / GenDate.TicksPerYear).Resolve()
                + "\n" + status
                + "\n\n" + "LW_Stewardship_Accounts".Translate(r.payments, r.paidTotal.ToString("0.##"), r.missed).Resolve()
                + (r.payments > 0 && InTenure(r.lastPaymentTick, paymentEnd) ? "\n" + "LW_Stewardship_Settled".Translate(Date(r.lastPaymentTick)).Resolve() : "")
                + (r.missed > 0 && InTenure(r.lastShortTick, end) ? "\n" + "LW_Stewardship_Short".Translate(Date(r.lastShortTick)).Resolve() : "")
                + (care.tick >= 0 ? "\n\n" + care.key.Translate(Date(care.tick)).Resolve() : "");
        }
    }
}
