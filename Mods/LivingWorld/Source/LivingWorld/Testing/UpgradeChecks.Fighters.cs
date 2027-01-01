using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;
using HarmonyLib;
using RimWorld;
using Verse;

namespace LivingWorld.Testing;

internal static partial class UpgradeChecks
{
    private sealed record Fighter(int Party, string Member, string PawnId, string Gear, int Pay, int Coins);
    private static readonly Dictionary<int, Fighter> fighters = new();
    private static readonly HashSet<int> delivered = new();

    private static void ReadFighters(XElement game)
    {
        XElement world = game.Element("world");
        foreach (XElement party in world.Element("worldObjects").Element("worldObjects").Elements("li")
            .Where(x => (string)x.Attribute("Class") == "LivingWorld.WorldParty" && (int?)x.Element("mission") == 5
                && (string)x.Element("phase") == "Returning"))
        {
            XElement member = party.Element("stock").Element("innerList").Elements("li").Single();
            XElement pawn = member;
            if ((string)member.Attribute("Class") == "Corpse")
            {
                string reference = member.Element("innerContainer").Element("innerList").Elements("li").Single().Value;
                pawn = world.Element("worldPawns").Element("pawnsDead").Elements("li").Single(x => "Thing_" + x.Element("id").Value == reference);
            }
            string gear = string.Join(",", new[] { pawn.Element("apparel")?.Element("wornApparel"), pawn.Element("equipment")?.Element("equipment"),
                    pawn.Element("inventory")?.Element("innerContainer") }.Elements("innerList").Elements("li").Select(x => x.Element("id").Value).OrderBy(x => x));
            int id = (int)party.Element("ID");
            fighters.Add(id, new Fighter(id, member.Element("id").Value, pawn.Element("id").Value, gear,
                (int)party.Element("pay"), (int)(float)party.Element("silver")));
        }
        var harmony = new Harmony("urekd.livingworld.test.upgrade.fighters");
        harmony.Patch(AccessTools.Method(typeof(WorldParty), "Arrive"),
            prefix: new HarmonyMethod(typeof(UpgradeChecks), nameof(BeforeHome)),
            postfix: new HarmonyMethod(typeof(UpgradeChecks), nameof(AfterHome)));
        AutoTest.OnBegin.Add(() =>
        {
            Case("fighter-setup", fighters.Count == 2 && fighters.Values.Count(f => f.Member != f.PawnId) == 1
                && fighters.Values.All(f => f.Gear.Length > 0 && f.Coins > 0 && f.Pay > 0)
                && fighters.Values.Select(f => f.Pay).Distinct().Count() == 2
                && fighters.Values.Select(f => f.Coins).Distinct().Count() == 2 && fighters.Values.Select(f => f.Gear).Distinct().Count() == 2,
                string.Join(", ", fighters.Values));
            foreach (Fighter f in fighters.Values)
            {
                WorldParty p = WorldParty.All.SingleOrDefault(x => x.ID == f.Party);
                Case("fighter-load", p != null && p.phase == PartyPhase.Returning && p.mission == (byte)EnvoyMission.PlayerMercenary
                    && p.pay == f.Pay && p.silver == f.Coins && Matches(p.GetDirectlyHeldThings()?.SingleOrDefault(), f), f.ToString());
            }
        });
        AutoTest.Checks.Add(() =>
        {
            Case("fighters21", delivered.Count == 2 && !WorldParty.All.Any(p => fighters.ContainsKey(p.ID)), $"delivered {delivered.Count}/2");
            return System.Array.Empty<string>();
        });
    }

    private static bool Matches(Thing member, Fighter f)
    {
        Pawn pawn = member is Corpse corpse ? corpse.InnerPawn : member as Pawn;
        return pawn != null && member.ThingID == f.Member && pawn.ThingID == f.PawnId && pawn.Dead == (member is Corpse)
            && string.Join(",", pawn.apparel.WornApparel.Cast<Thing>().Concat(pawn.equipment.AllEquipmentListForReading)
                .Concat(pawn.inventory.innerContainer).Select(x => x.ThingID).OrderBy(x => x)) == f.Gear;
    }

    private static void BeforeHome(WorldParty __instance, out (Map map, int coins) __state)
    {
        Map home = fighters.ContainsKey(__instance.ID) ? __instance.PlayerHome() : null;
        __state = (home, Demands.ColonySilver(home));
    }

    private static void AfterHome(WorldParty __instance, (Map map, int coins) __state)
    {
        if (!fighters.TryGetValue(__instance.ID, out Fighter f)) return;
        Map home = __state.map;
        Case("fighter-home", home != null && delivered.Add(f.Party) && __instance.silver == 0
            && Demands.ColonySilver(home) - __state.coins == f.Coins
            && Matches(home.listerThings.AllThings.SingleOrDefault(t => t.ThingID == f.Member), f), f.ToString());
    }
}
