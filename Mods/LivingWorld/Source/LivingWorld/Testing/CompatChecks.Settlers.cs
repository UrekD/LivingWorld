using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;

namespace LivingWorld.Testing;

public static partial class CompatChecks
{
    private static string ProtectionFee()
    {
        Map map = Find.AnyPlayerHomeMap;
        Faction enemy = MfmSender(map);
        var queue = Traverse.Create(Find.Storyteller.incidentQueue).Field("queuedIncidents").GetValue<List<QueuedIncident>>();
        var before = queue.ToList();
        var windows = new HashSet<Window>(Find.WindowStack.Windows);
        Thing silver = ThingMaker.MakeThing(ThingDefOf.Silver);
        silver.stackCount = ThingDefOf.Silver.stackLimit;
        IntVec3 cell = CellFinder.RandomClosewalkCellNear(map.Center, map, 8);
        bool home = map.areaManager.Home[cell];
        try
        {
            GenSpawn.Spawn(silver, cell, map);
            map.areaManager.Home[cell] = true;
            foreach (bool pay in new[] { true, false })
            {
                var def = DefDatabase<IncidentDef>.GetNamed(pay ? "ProtectionFee" : "ProtectionFeeLTS");
                var parms = BridgeChecks.RaidOf(map, enemy, PawnsArrivalModeDefOf.EdgeWalkIn);
                UnmarchedRaids.LastLine = null;
                bool ran = def.Worker.TryExecute(parms);
                Dialog_NodeTree dialog = Find.WindowStack.Windows.OfType<Dialog_NodeTree>().Single(w => !windows.Contains(w));
                var node = Traverse.Create(dialog).Field("curNode").GetValue<DiaNode>();
                DiaOption option = node.options[pay ? 0 : 1];
                WChk("fee", ran && !option.disabled && UnmarchedRaids.LastLine == null, $"{def.defName} demand: {UnmarchedRaids.LastLine}");
                option.action();
                Find.WindowStack.TryRemove(dialog, false);
                WChk("fee", queue.Count == before.Count + (pay ? 0 : 1), $"unexpected raid queue after {def.defName}");
            }
            QueuedIncident later = queue.Except(before).Single();
            IncidentParms attack = later.FiringIncident.parms;
            WChk("fee", later.FireTick > Find.TickManager.TicksGame && later.FiringIncident.def == IncidentDefOf.RaidEnemy,
                "refusal did not schedule a later raid");
            attack.forced = true;
            BridgeChecks.FireAtOnce(map, later.FiringIncident.def.Worker, attack, out bool fired);
            WChk("fee", fired && UnmarchedRaids.LastLine?.Contains("it was forced") == true, "the later attack went unreported");
        }
        finally
        {
            queue.Clear();
            queue.AddRange(before);
            foreach (var dialog in Find.WindowStack.Windows.OfType<Dialog_NodeTree>().Where(w => !windows.Contains(w)).ToList())
                Find.WindowStack.TryRemove(dialog, false);
            if (silver.Spawned) silver.Destroy();
            map.areaManager.Home[cell] = home;
        }
        return null;
    }
}
