using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing
{
    internal static class TraceChecks
    {
        private static readonly MethodInfo outer = AccessTools.PropertyGetter(typeof(WorldInspectPane), nameof(WorldInspectPane.CurTabs));
        private static IEnumerable<InspectTabBase> replacement;
        private static int faultHits;

        // Parts B and D call this from their own checks with a qualifying selection already in the real pane.
        internal static void Inspector(List<string> problems)
        {
            if (!TraceSelection.TryGet(out TraceSelection selection) || !WITab_LocalTraces.HasSections(selection))
            {
                const string skip = "traces inspector SKIP: a live selection with a provider section is required";
                Log.Message("[LivingWorld:test] " + skip);
                problems.Add(skip);
                return;
            }

            WorldInterface ui = selection.Component.world.UI;
            WorldInspectPane pane = ui.inspectPane;
            WorldSelector selector = ui.selector;
            PlanetTile selectedTile = selector.SelectedTile;
            InspectTabBase shared = InspectTabManager.GetSharedInstance(typeof(WITab_LocalTraces));
            var first = new WITab_SettlementLife();
            var second = new WITab_SettlementLife();
            var foreign = new List<InspectTabBase> { first, null, second, first };
            var duplicates = new List<InspectTabBase> { first, shared, null, shared, second, first };
            var harmony = new Harmony("urekd.livingworld.test.trace-inspector");

            void Expect(bool condition, string failure)
            {
                if (!condition) problems.Add("traces inspector: " + failure);
            }

            IEnumerable<InspectTabBase> ReadPane() => (IEnumerable<InspectTabBase>)outer.Invoke(pane, null);

            try
            {
                Expect(shared.IsVisible && ReadPane()?.Count(tab => tab == shared) == 1, "missing live supplemental tab");
                harmony.Patch(outer, prefix: new HarmonyMethod(typeof(TraceChecks), nameof(ReplaceTabs)));
                try
                {
                    replacement = null;
                    faultHits = 0;
                    Expect(ReadPane() == null && faultHits == 1, "skipped outer null was changed or fault missed");
                    replacement = foreign;
                    faultHits = 0;
                    Expect(ReferenceEquals(ReadPane(), foreign) && faultHits == 1, "skipped outer list was wrapped or fault missed");
                }
                finally
                {
                    harmony.Unpatch(outer, HarmonyPatchType.Prefix, harmony.Id);
                }

                MethodInfo inner = selection.Object?.GetType().GetMethod(nameof(WorldObject.GetInspectTabs), Type.EmptyTypes);
                // Harmony requires the declaring type even when the selected object inherits the implementation.
                if (inner != null) inner = AccessTools.DeclaredMethod(inner.DeclaringType, inner.Name, Type.EmptyTypes);
                if (inner != null)
                {
                    harmony.Patch(inner, prefix: new HarmonyMethod(typeof(TraceChecks), nameof(ReplaceTabs)));
                    try
                    {
                        foreach (IEnumerable<InspectTabBase> source in new[] { null, foreign, duplicates })
                        {
                            replacement = source;
                            faultHits = 0;
                            Expect(ReferenceEquals(inner.Invoke(selection.Object, null), source) && faultHits == 1,
                                "inner getter changed its result or fault missed");
                            InspectTabBase[] expected = source == duplicates
                                ? new InspectTabBase[] { first, shared, null, second, first }
                                : (source ?? Array.Empty<InspectTabBase>()).Append(shared).ToArray();
                            var composed = ReadPane();
                            Expect(composed?.SequenceEqual(expected) == true && faultHits == 2,
                                "outer getter changed source order, lost or duplicated a tab, or inner fault missed");
                        }
                        Expect(duplicates.SequenceEqual(new InspectTabBase[] { first, shared, null, shared, second, first })
                            && foreign.SequenceEqual(new InspectTabBase[] { first, null, second, first }), "a shared source list was mutated");
                    }
                    finally
                    {
                        harmony.Unpatch(inner, HarmonyPatchType.Prefix, harmony.Id);
                    }
                }

                int enumerations = 0;
                IEnumerable<InspectTabBase> Lazy(bool changeSelection)
                {
                    enumerations++;
                    yield return first;
                    if (changeSelection) selector.ClearSelection();
                    yield return second;
                }

                IEnumerable<InspectTabBase> ReadLazy(bool changeSelection)
                {
                    var source = Lazy(changeSelection);
                    if (inner == null)
                    {
                        Patch_WorldInspectPane_CurTabs_Traces.Postfix(pane, true, ref source);
                        return source;
                    }
                    try
                    {
                        harmony.Patch(inner, prefix: new HarmonyMethod(typeof(TraceChecks), nameof(ReplaceTabs)));
                        replacement = source;
                        faultHits = 0;
                        Expect(ReferenceEquals(inner.Invoke(selection.Object, null), source), "inner lazy result was wrapped");
                        var result = ReadPane();
                        Expect(faultHits == 2, "lazy inner getter fault missed");
                        return result;
                    }
                    finally
                    {
                        harmony.Unpatch(inner, HarmonyPatchType.Prefix, harmony.Id);
                    }
                }

                var lazy = ReadLazy(changeSelection: false);
                Expect(enumerations == 0, "lazy source was enumerated by a getter");
                Expect(lazy?.SequenceEqual(new[] { first, second, shared }) == true && enumerations == 1,
                    "lazy source did not append the supplemental tab exactly once");
                lazy = ReadLazy(changeSelection: true);
                Expect(lazy?.SequenceEqual(new[] { first, second }) == true && enumerations == 2 && !selection.IsCurrent,
                    "a selection change during delivery appended a stale supplemental tab");
                Expect(ReadPane() == null && !shared.IsVisible, "an empty selection retained a tab");
                RestoreSelection();
                Expect(shared.IsVisible && ReadPane()?.Count(tab => tab == shared) == 1, "a fresh selection did not recover the tab");

                var nullInput = (IEnumerable<InspectTabBase>)null;
                Patch_WorldInspectPane_CurTabs_Traces.Postfix(pane, true, ref nullInput);
                Expect(nullInput?.SequenceEqual(new[] { shared }) == true, "eligible original null did not gain the shared tab");
                var nullPane = (IEnumerable<InspectTabBase>)foreign;
                Patch_WorldInspectPane_CurTabs_Traces.Postfix(null, true, ref nullPane);
                Expect(ReferenceEquals(nullPane, foreign), "null instance changed the result");

                bool Guarded()
                {
                    var result = (IEnumerable<InspectTabBase>)foreign;
                    Patch_WorldInspectPane_CurTabs_Traces.Postfix(pane, true, ref result);
                    return ReferenceEquals(result, foreign) && TraceContext.Live == null && !shared.IsVisible && nullInput?.Any() == false;
                }

                var before = ReadState(selection.Component);
                Expect(Task.Run(Guarded).GetAwaiter().GetResult(), "off-thread callback or delayed enumeration touched the supplemental tab");
                int offset = SimClock.Offset;
                try
                {
                    SimClock.Offset = -1;
                    Expect(Guarded(), "history callback or delayed enumeration touched the supplemental tab");
                }
                finally { SimClock.Offset = offset; }
                bool prepared = selection.Component.preparedForRemoval;
                try
                {
                    selection.Component.preparedForRemoval = true;
                    Expect(Guarded(), "prepared callback or delayed enumeration touched the supplemental tab");
                }
                finally { selection.Component.preparedForRemoval = prepared; }
                Expect(before == ReadState(selection.Component), "a guarded read changed RNG, the ID cursor or Chronicle");
            }
            finally
            {
                replacement = null;
                RestoreSelection();
            }

            void RestoreSelection()
            {
                if (selection.IsCurrent) return;
                selector.ClearSelection();
                if (selection.Object == null) selector.SelectedTile = selectedTile;
                else selector.Select(selection.Object, playSound: false);
            }
        }

        private static bool ReplaceTabs(ref IEnumerable<InspectTabBase> __result)
        {
            faultHits++;
            __result = replacement;
            return false;
        }

        private static (uint seed, uint iterations, int stack, int id, int entries, int revision) ReadState(LivingWorldComponent comp)
        {
            Type rand = typeof(Rand);
            return ((uint)AccessTools.Field(rand, "seed").GetValue(null), (uint)AccessTools.Field(rand, "iterations").GetValue(null),
                ((ICollection)AccessTools.Field(rand, "stateStack").GetValue(null)).Count, comp.IdHighWater, comp.chronicle.Count, comp.chronicle.Revision);
        }
    }
}
