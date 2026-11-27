using System;
using System.Linq;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing;

public static partial class AgencyChecks
{
    private static void CheckTownMemory()
    {
        var life = TradeTown();
        if (life?.LastTrade is not { } trade || TradeFields(trade) != TradeFields(savedTrade.memory))
            throw new InvalidOperationException("Town memory requires the verified trade round trip");

        var town = life.Settlement;
        var owner = town.Faction;
        var captor = Find.FactionManager.AllFactions.First(f => f != owner && !f.IsPlayer && FactionState.IsSimulated(f));
        int tick = trade.Tick;
        ChronicleEntry Entry(int id, int at, string def, string text, int? townId = null, bool player = false) => new()
        {
            id = id, ticksAbs = at, defName = def, text = text, worldObjectId = townId ?? town.ID,
            tile = town.Tile, involvesPlayer = player,
        };
        var growth = Entry(1, tick + 2, "LW_SettlementGrew", "The town grew.");
        var winner = Entry(9, tick + 3, "LW_SettlementCaptured", $"{captor.Name} captured {town.Label} from {owner.Name}.");
        var log = new ChronicleLog();
        log.entries.AddRange(new[] { growth,
            Entry(2, tick - 1, "LW_SettlementShrank", "Older change."),
            Entry(3, tick, "LW_SettlementPlundered", "Same tick as the trade."),
            Entry(4, tick + 4, "LW_Famine", "Former town on the same tile.", int.MaxValue - 2),
            Entry(5, tick + 4, "LW_Famine", "Tile-only record.", -1),
            Entry(6, tick + 5, "LW_SettlementCaptured", "  "),
            Entry(7, tick + 6, "LW_AidDelivered", "Aid was credited here after a direct sale.", player: true) });
        var tab = TownMarketAdviceChecks.Tab;
        var comp = TraceContext.Live;
        var live = comp.chronicle;
        string Row(ChronicleEntry entry) => $"Later recorded here · {entry.DateString}: {entry.text}";
        Settlement MakeTown(int id)
        {
            var fixture = new Settlement { ID = id, def = town.def, Tile = town.Tile };
            fixture.SetFaction(town.Faction);
            fixture.PostMake();
            var fixtureLife = fixture.GetComponent<CompSettlementLife>();
            fixtureLife.initialized = true;
            fixtureLife.LastTrade = trade;
            return fixture;
        }
        var former = MakeTown(int.MaxValue - 2);
        var rebuilt = MakeTown(int.MaxValue - 1);
        try
        {
            comp.chronicle = log;
            var snap = live.Snapshot();
            object ReadState() => (GuardState(life), comp.chronicle, live.Revision, comp.factionStates.Count,
                comp.followed.Count, Follows.Revision, Find.LetterStack.LettersListForReading.Count, GenTicks.TicksGame, GenTicks.TicksAbs);
            var before = ReadState();
            var shownGrowth = (growth.id, Row(growth));
            TradeExpect(tab.ReadTownMemory(life) == shownGrowth && tab.ReadTownMemory(life) == shownGrowth,
                "town memory builds and reuses the dated visible row");
            TradeExpect(before.Equals(ReadState())
                && live.PendingDigest.SequenceEqual(snap.pending) && live.FollowCandidates.SequenceEqual(snap.candidates)
                && log.PendingDigest.Count == 0 && log.FollowCandidates.Count == 0,
                "town memory reads preserve RNG, clocks, Chronicle, queues, letters, IDs, factions and follows");

            town.SetFaction(captor);
            log.entries.Add(Entry(8, winner.ticksAbs, "LW_Famine", "Same tick as the capture, lower ID."));
            log.entries.Add(winner);
            log.entries.Add(Entry(10, growth.ticksAbs, "LW_SettlementShrank", "Older tick with a higher ID."));
            log.Revision++;
            TradeExpect(WITab_SettlementLife.LatestTownChange(log, town.ID, trade) == winner,
                "town memory ranks exact-town changes by tick before using ID to break a tie");
            string ownerLine = "LW_TradeMemory_Owner".Translate(trade.OwnerLabel, captor.Name).Resolve();
            TradeExpect(TradeTown() == life && life.LastTrade == trade && town.Faction == captor
                && SettlementTradeMemory.Lines(life).Contains(ownerLine)
                && tab.ReadTownMemory(life) == (winner.id, Row(winner)),
                "same-town capture refreshes the warm memory with saved text beside the changed owner");

            log.RollbackAfter(7);
            TradeExpect(tab.ReadTownMemory(life) == shownGrowth, "town memory exposes the retained fallback after pruning");
            var replacement = Entry(10, tick + 3, "LW_Famine", "The town ran short of food.");
            comp.chronicle = new ChronicleLog { Revision = log.Revision, entries = { replacement } };
            TradeExpect(tab.ReadTownMemory(life) == (replacement.id, Row(replacement)), "town memory refreshes for a new log at the same revision");
            life.LastTrade = new SettlementTradeMemory(replacement.ticksAbs, trade.OwnerId, trade.OwnerLabel, trade.Scar);
            TradeExpect(tab.ReadTownMemory(life) == default, "town memory refreshes for a new stamp and excludes a change at the same tick");
            life.LastTrade = trade;
            TradeExpect(tab.ReadTownMemory(life).row == Row(replacement), "town memory warms the view before removal");
            comp.preparedForRemoval = true;
            TradeExpect(tab.ReadTownMemory(life) == default, "town memory clears on a save prepared for removal");
            comp.preparedForRemoval = false;
            life.LastTrade = null;
            TradeExpect(tab.ReadTownMemory(life) == default, "town memory requires the retained trade stamp after removal");

            comp.chronicle = log;
            Find.WorldObjects.Add(former);
            var formerLife = former.GetComponent<CompSettlementLife>();
            TradeExpect(tab.ReadTownMemory(formerLife).row == Row(log.entries.Single(e => e.worldObjectId == former.ID)),
                "town memory warms the selected object before despawn");
            Find.WorldObjects.Remove(former);
            TradeExpect(tab.ReadTownMemory(formerLife) == default, "town memory rejects a despawned selection");
            Find.WorldObjects.Add(former);
            tab.ReadTownMemory(formerLife);
            Find.WorldObjects.Remove(former);
            Find.WorldObjects.Add(rebuilt);
            TradeExpect(tab.ReadTownMemory(rebuilt.GetComponent<CompSettlementLife>()) == default,
                "town memory ignores the former town ID on the same tile");
        }
        finally
        {
            town.SetFaction(owner);
            comp.chronicle = live;
            comp.preparedForRemoval = false;
            life.LastTrade = trade;
            if (former.Spawned) Find.WorldObjects.Remove(former);
            if (rebuilt.Spawned) Find.WorldObjects.Remove(rebuilt);
        }
    }
}
