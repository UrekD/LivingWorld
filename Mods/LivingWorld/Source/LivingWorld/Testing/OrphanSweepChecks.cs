using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;
using Verse.AI.Group;

namespace LivingWorld.Testing
{
    /// <summary>
    /// Red/green for the silent RemoveLord hook. With the switch on (LIVINGWORLD_SILENT_LORD_HOOK=1) every group context
    /// whose lord vanished must be settled by the sweep within about an hour, each exactly once, and a save made in the
    /// broken state heals after loading. With the hook working the counter stays 0.
    /// </summary>
    internal static class OrphanSweepChecks
    {
        private const string Tag = "[LivingWorld:test] orphan-sweep";

        private static readonly Dictionary<int, int> OrphansSeen = new Dictionary<int, int>();
        private static readonly HashSet<int> Healed = new HashSet<int>();
        private static readonly List<int> StagedHeal = new List<int>();
        private static readonly List<string> Late = new List<string>();
        private static int settledSeen;
        private static int counterAtSave = -1;

        internal static void Register()
        {
            if (AutoTest.Plan != "normal") return;
            if (SilentLordHook.Enabled)
            {
                AutoTest.Hourly.Add(Hourly);
                AutoTest.BeforeSave.Add(StageBrokenSave);
                AutoTest.AfterReload.Add(RememberStaged);
            }
            AutoTest.Checks.Add(Final);
        }

        private static Lord FindLord(int lordId)
        {
            foreach (Map map in Find.Maps)
            {
                LordManager managers = map?.lordManager;
                if (managers == null) continue;
                foreach (Lord lord in managers.lords)
                    if (lord.loadID == lordId) return lord;
            }
            return null;
        }

        private static void Hourly()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp == null) return;
            int now = Find.TickManager.TicksGame;
            foreach (IncidentContext ctx in comp.contexts.ToArray())
                if (FindLord(ctx.lordId) == null && !OrphansSeen.ContainsKey(ctx.id))
                    OrphansSeen[ctx.id] = now;
            foreach (int id in OrphansSeen.Keys.ToArray())
            {
                if (comp.contexts.Any(c => c.id == id)) continue;
                int ageTicks = now - OrphansSeen[id];
                // Observation is hourly, so the bound is about an hour plus the gap to the next sweep.
                if (ageTicks > GenDate.TicksPerHour * 2)
                    Late.Add($"context {id} was still unsettled {ageTicks / GenDate.TicksPerHour:F1}h after its lord vanished");
                else
                {
                    settledSeen++;
                    Healed.Add(id);
                }
                OrphansSeen.Remove(id);
            }
        }

        // Orphan a live context's lord by removing it while the hook is silenced — the state the bug leaves behind.
        // Prefer a visit group, then a trader; a9's own post-reload cleanup eats an Aid context it staged, which
        // makes the heal attribution ambiguous there.
        private static void StageBrokenSave()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp == null) return;
            IncidentContext pick = null;
            foreach (IncidentContext ctx in comp.contexts)
            {
                if (FindLord(ctx.lordId) == null) continue;
                if (ctx.kind == ContextKind.Visit || ctx.kind == ContextKind.Trade) { pick = ctx; break; }
                pick ??= ctx;
            }
            if (pick == null)
            {
                Log.Message($"{Tag}: no live context to stage at the save; the heal-after-load path stays untested");
                return;
            }
            Lord stagedLord = FindLord(pick.lordId);
            stagedLord.lordManager.RemoveLord(stagedLord); // the silenced postfix leaves the context behind
            StagedHeal.Add(pick.id);
            counterAtSave = Bridge.OrphanSettled;
            Log.Message($"{Tag}: staged a broken save around context {pick.id} ({pick.kind})");
        }

        private static void RememberStaged()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp == null) return;
            foreach (int id in StagedHeal)
            {
                if (comp.contexts.Any(c => c.id == id)) continue; // still loaded: the hourly observation below tracks it
                // The loaded game ticks a few frames before this hook: the post-load sweep may have settled it already.
                if (Bridge.OrphanSettled > counterAtSave) Healed.Add(id);
                else Log.Message($"{Tag}: staged context {id} vanished without the counter moving");
            }
        }

        private static IEnumerable<string> Final()
        {
            var problems = new List<string>(Late);
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            // End-of-run orphans are younger than the last hourly sweep; give them the sweep the next tick would give them.
            if (comp != null && SilentLordHook.Enabled) Bridge.SweepOrphanedContexts();
            if (comp != null)
                foreach (IncidentContext ctx in comp.contexts)
                    if (FindLord(ctx.lordId) == null)
                        problems.Add($"{Tag}: context {ctx.id} ({ctx.kind}) ended the run with its lord gone and unsettled");
            if (!SilentLordHook.Enabled)
            {
                if (Bridge.OrphanSettled != 0)
                    problems.Add($"{Tag}: the sweep settled {Bridge.OrphanSettled} context(s) with the hook working (want 0)");
            }
            else
            {
                if (Bridge.OrphanSettled <= 0)
                    problems.Add($"{Tag}: with the hook silenced the sweep settled nothing");
                if (OrphansSeen.Count > 0)
                    problems.Add($"{Tag}: {OrphansSeen.Count} orphaned context(s) were still unsettled at the end");
                foreach (int id in StagedHeal)
                    if (comp != null && comp.contexts.Any(c => c.id == id))
                        problems.Add($"{Tag}: the save made in the broken state did not heal context {id}");
                Log.Message($"{Tag}: settled={settledSeen} counter={Bridge.OrphanSettled} staged={StagedHeal.Count} healed={Healed.Count}");
            }
            return problems;
        }
    }
}