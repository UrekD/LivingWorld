using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;
using static LivingWorld.Testing.CommsHubChecks;

namespace LivingWorld.Testing;

public static partial class DiplomacyChecks
{
    static partial void RegisterPeaceConversation()
    {
        if (AutoTest.Plan == "diplomacy")
            AutoTest.Checks.Add(() => new[] { Run("preview and return", PeaceConversation, "peace-conversation") }.Where(p => p != null));
        if (AutoTest.Plan != "commshub") return;
        (int party, int from, int to)? links = null;
        AutoTest.BeforeSave.Add(() =>
        {
            var town = Find.WorldObjects.Settlements.FirstOrDefault(t => IsTalkableTown(t) && t.Faction.HostileTo(Faction.OfPlayer)
                && PlayerDiplomacy.CannotSend(t.Faction) == null && !PlayerDiplomacy.PeaceCapped(t.Faction));
            if (town == null) return;
            var desk = Open(CommandFor(town));
            Sender(desk, "LW_Dipl_PeaceNoGift".Translate(), true)?.Invoke();
            if (PlayerDiplomacy.EnvoyTo(town.Faction) is WorldParty envoy) links = (envoy.ID, envoy.originId, envoy.destinationId);
            desk.Close(doCloseSound: false);
        });
        AutoTest.AfterReload.Add(() =>
        {
            if (links is { } expected && WorldParty.All.SingleOrDefault(p => p.ID == expected.party) is WorldParty envoy
                && envoy.mission == (byte)EnvoyMission.PlayerPeace && envoy.Origin?.ID == expected.from && envoy.Destination?.ID == expected.to)
                Log.Message($"[LivingWorld:test] peace-conversation ordinary envoy {envoy.ID} and both links reloaded");
            else problems.Add("ordinary free peace envoy or its links were missing after reload");
        });
        AutoTest.Checks.Add(() => problems);
    }

    private static void PeaceConversation()
    {
        using var radio = new RadioFixture();
        radio.SetUp();
        radio.SetRelation(FactionRelationKind.Hostile);
        Faction faction = radio.Faction;
        Map home = radio.Map;
        var world = LivingWorldComponent.Instance;
        var state = world.ExistingStateFor(faction);
        int cooldown = state.lastPlayerEnvoyTick;
        var cache = Field<Dictionary<Faction, List<GoodwillSituationManager.CachedSituation>>>(Find.GoodwillSituationManager, "cachedData");
        var town = state.settlements.Select(s => s.Settlement).First(IsTalkableTown);
        var command = CommandFor(town);
        var relation = faction.RelationWith(Faction.OfPlayer);
        var stock = home.listerThings.ThingsOfDef(ThingDefOf.Silver).ToDictionary(t => t, t => t.IsForbidden(Faction.OfPlayer));
        var added = new List<Thing>();
        WorldParty envoy = null;
        var messages = Traverse.Create(typeof(Messages)).Field("liveMessages").GetValue<List<Message>>();
        var originalMessages = messages.ToArray();
        string free = "LW_Dipl_PeaceNoGift".Translate();
        int gift = PlayerDiplomacy.SuggestedGift();
        string paid = "LW_Dipl_PeaceGift".Translate(gift);
        string Status(Dialog_Diplomacy desk) => Field<string>(desk, "peaceStatus");
        object Row(Dialog_Diplomacy desk, string label) => Field<System.Collections.IEnumerable>(desk, "options").Cast<object>()
            .Single(o => Field<string>(o, "label") == label);
        object Snapshot() => (relation.kind, relation.baseGoodwill, world.IdHighWater, world.chronicle.Revision, world.factionStates.Count,
            Find.LetterStack.LettersListForReading.Count, WorldParty.All.Count, Demands.ColonySilver(home),
            Traverse.Create(typeof(Rand)).Property("StateCompressed").GetValue<ulong>());
        cache.Remove(faction, out var saved);
        try
        {
            var before = Snapshot();
            var desk = Open(command);
            Expect(Status(desk) == "LW_Dipl_PeaceUnavailable".Translate().Resolve() && Sender(desk, free) == null,
                "cold desk offered a peace estimate");
            desk.Close(doCloseSound: false);
            Expect(!cache.ContainsKey(faction) && Equals(before, Snapshot()), "opening and closing the cold desk changed simulation state");

            cache[faction] = new() { new() { maxGoodwill = -20 } };
            desk = Open(command);
            Expect(Status(desk)?.Contains("-20") == true && Sender(desk, free) == null, "negative cap failed to block peace");
            cache[faction].Clear();
            foreach (Thing silver in stock.Keys) silver.SetForbidden(true, false);
            desk = Open(command);
            Settlement destination = PlayerDiplomacy.Destination(faction, home);
            string route = Field<string>(desk, "intro");
            Expect(route.Contains(home.Parent.Label) && route.Contains(destination.Label), "desk omitted the payer or destination");
            Expect(Sender(desk, free, true) != null && Sender(desk, paid, true) == null &&
                Field<float>(Row(desk, free), "chance") == PlayerDiplomacy.PeaceChance(faction, 0) &&
                Field<float>(Row(desk, paid), "chance") == PlayerDiplomacy.PeaceChance(faction, gift) &&
                Field<string>(Row(desk, paid), "desc") == "LW_Dipl_PeaceGiftDesc".Translate().Resolve(), "peace odds, affordability or refusal warning differed");
            desk.Close(doCloseSound: false);

            int silverLeft = gift;
            foreach (var cell in GenRadial.RadialCellsAround(home.Center, 10f, true).Where(c => c.Standable(home) && c.GetFirstItem(home) == null))
            {
                Thing stack = ThingMaker.MakeThing(ThingDefOf.Silver);
                stack.stackCount = Math.Min(silverLeft, stack.def.stackLimit);
                added.Add(GenSpawn.Spawn(stack, cell, home));
                if ((silverLeft -= stack.stackCount) == 0) break;
            }
            Expect(silverLeft == 0, "could not place fixture silver");
            desk = radio.OpenCallDesk();
            Action send = Sender(desk, paid, true);
            Expect(send != null, "powered desk did not offer the funded gift");
            send();
            desk.Close(doCloseSound: false);
            envoy = PlayerDiplomacy.EnvoyTo(faction);
            Expect(envoy != null && envoy.Origin == home.Parent && envoy.Destination == destination && envoy.silver == gift
                && Demands.ColonySilver(home) == 0
                && messages.LastOrDefault()?.lookTargets.TryGetPrimaryTarget().WorldObject == envoy, "legacy payment, envoy or dispatch link failed");
            desk = Open(command);
            Expect(Field<string>(desk, "cannot")?.Contains(destination.Label) == true, "outbound envoy had no destination status");
            envoy.Tile = destination.Tile;
            envoy.TurnBack();
            Expect(envoy.destinationTile == destination.Tile && envoy.EstimateArrivalForKnownDestination(home.Tile) > 0,
                "ordinary return did not estimate the home leg");
            desk = Open(command);
            Expect(Field<string>(desk, "cannot")?.Contains($"with {gift} silver") == true, "ordinary return hid its silver and ETA");
        }
        finally
        {
            if (saved == null) cache.Remove(faction);
            else cache[faction] = saved;
            state.lastPlayerEnvoyTick = cooldown;
            envoy?.Disband();
            foreach (Thing t in added.Where(t => !t.Destroyed)) t.Destroy();
            foreach (var pair in stock) pair.Key.SetForbidden(pair.Value, false);
            messages.Clear();
            messages.AddRange(originalMessages);
        }
    }
}

public static partial class UiTour
{
    static partial void AddPeaceConversationSteps(List<(string, Action)> steps)
    {
        if (Environment.GetEnvironmentVariable("LIVINGWORLD_UI_TOUR_PEACE_ONLY") == "1") steps.Clear();
        steps.Add(("comms-peace-offer", () =>
        {
            var radio = new RadioFixture();
            Dialog_Diplomacy desk = null;
            HoldTraceFixture(() =>
            {
                try { desk?.Close(doCloseSound: false); }
                finally { radio.Dispose(); }
            });
            radio.SetUp();
            radio.SetRelation(FactionRelationKind.Hostile);
            desk = radio.OpenCallDesk();
            Expect(desk != null, "tour did not open the powered peace offer");
        }));
    }
}
