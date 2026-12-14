using System;
using System.Linq;
using System.Xml;
using HarmonyLib;
using Verse;

namespace LivingWorld.Testing;

internal static class FactionStateLoadChecks
{
    private static string fixture;
    private static int? expectedCount;

    internal static void Register()
    {
        fixture = Environment.GetEnvironmentVariable("LIVINGWORLD_TEST_FACTION_STATES");
        if (fixture is "verify1" or "verify2")
        {
            AutoTest.OnBegin.Insert(0, () => AuditBChecks.Verify(fixture == "verify2"));
            return;
        }
        if (fixture is not ("missing" or "null-entry")) return;

        var expose = AccessTools.Method(typeof(LivingWorldComponent), nameof(LivingWorldComponent.ExposeData));
        new Harmony("urekd.livingworld.test.factionstateload").Patch(expose,
            prefix: new HarmonyMethod(typeof(FactionStateLoadChecks), nameof(AlterLoadXml)));
        AutoTest.OnBegin.Add(CheckLoadedStates);
    }

    private static void AlterLoadXml()
    {
        if (Scribe.mode != LoadSaveMode.LoadingVars || Scribe.loader?.curXmlParent?["factionStates"] is not XmlElement list
            || list.ChildNodes.Count == 0) return;

        // Exercise the real Scribe load while keeping the original save file intact.
        if (fixture == "missing")
        {
            list.ParentNode.RemoveChild(list);
            expectedCount = 0;
        }
        else
        {
            expectedCount = list.ChildNodes.Count;
            XmlElement entry = list.OwnerDocument.CreateElement("li");
            entry.SetAttribute("IsNull", "True");
            list.AppendChild(entry);
        }
    }

    private static void CheckLoadedStates()
    {
        var states = LivingWorldComponent.Instance?.factionStates;
        var factions = Find.FactionManager.AllFactionsListForReading;
        if (!expectedCount.HasValue || states == null || states.Count != expectedCount.Value
            || states.Any(state => state == null || state.faction != factions.Find(f => f.loadID == state.factionId)))
            throw new InvalidOperationException($"Faction state load fixture ({fixture}) did not load and resolve the expected entries.");
        LWLog.Message($"[LivingWorld:test] faction state load fixture={fixture} states={states.Count}");
    }
}
