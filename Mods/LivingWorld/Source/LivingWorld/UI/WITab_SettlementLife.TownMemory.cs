using RimWorld.Planet;
using Verse;

namespace LivingWorld;

public partial class WITab_SettlementLife
{
    private readonly System.WeakReference<Settlement> memoryTown = new(null);
    private readonly System.WeakReference<ChronicleLog> memoryLog = new(null);
    private (int revision, SettlementTradeMemory trade, (int? entryId, string row) display) townMemory;

    internal static ChronicleEntry LatestTownChange(ChronicleLog log, int townId, SettlementTradeMemory trade)
    {
        if (log?.entries == null || townId < 0 || trade == null || trade.Tick < 0) return null;

        ChronicleEntry latest = null;
        foreach (ChronicleEntry entry in log.entries)
        {
            if (entry == null || entry.worldObjectId != townId || entry.ticksAbs <= trade.Tick
                || string.IsNullOrWhiteSpace(entry.text)) continue;
            if (entry.defName is not ("LW_SettlementGrew" or "LW_SettlementShrank" or "LW_Famine"
                or "LW_SettlementPlundered" or "LW_SettlementCaptured" or "LW_SettlementReclaimed" or "LW_TownLiberated" or "LW_RisingBacked"))
                continue;
            if (latest == null || entry.ticksAbs > latest.ticksAbs || (entry.ticksAbs == latest.ticksAbs && entry.id > latest.id))
                latest = entry;
        }
        return latest;
    }

    internal (int? entryId, string row) ReadTownMemory(CompSettlementLife life)
    {
        var world = TraceContext.Live;
        Settlement town = life?.Settlement;
        if (LivingWorldMod.PreparingForRemoval || town is not { Destroyed: false }
            || world?.world.worldObjects?.Contains(town) != true || !life.Active
            || life.LastTrade is not { } trade || world.chronicle is not { } log)
        {
            townMemory = default;
            return default;
        }

        if (townMemory.trade == trade && townMemory.revision == log.Revision
            && memoryTown.TryGetTarget(out var cachedTown) && ReferenceEquals(cachedTown, town)
            && memoryLog.TryGetTarget(out var cachedLog) && ReferenceEquals(cachedLog, log))
            return townMemory.display;

        ChronicleEntry latest = LatestTownChange(log, town.ID, trade);
        memoryTown.SetTarget(town);
        memoryLog.SetTarget(log);
        string row = latest == null ? null : "LW_TownMemory_Later".Translate(latest.DateString, latest.text).Resolve();
        townMemory = (log.Revision, trade, (latest?.id, row));
        return townMemory.display;
    }
}
