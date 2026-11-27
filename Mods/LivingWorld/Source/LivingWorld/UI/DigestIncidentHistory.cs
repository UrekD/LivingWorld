using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Xml;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    internal static class DigestIncidentHistory
    {
        private const string SaveTag = "livingWorldDigestIncidentIds";
        internal const int MaxLinks = 64;
        private const int MaxIds = MaxLinks * 2;
        private static readonly ConditionalWeakTable<Letter, List<int>> Tags = new();
        private static readonly MethodInfo Expose = AccessTools.DeclaredMethod(typeof(Letter), nameof(Letter.ExposeData));
        private static readonly MethodInfo Choices = AccessTools.DeclaredPropertyGetter(typeof(StandardLetter), nameof(StandardLetter.Choices));
        private static readonly MethodInfo ChoicesMoveNext = Choices == null ? null : AccessTools.EnumeratorMoveNext(Choices);
        private static readonly MethodInfo OpenLetter = AccessTools.DeclaredMethod(typeof(ChoiceLetter), nameof(ChoiceLetter.OpenLetter));
        private static readonly MethodInfo Receive = AccessTools.DeclaredMethod(typeof(LetterStack), nameof(LetterStack.ReceiveLetter),
            new[] { typeof(Letter), typeof(string), typeof(int), typeof(bool) });
        private static readonly MethodInfo[] Factories = AccessTools.GetDeclaredMethods(typeof(LetterMaker))
            .Where(method => method.Name == nameof(LetterMaker.MakeLetter)).ToArray();

        private static bool Compatible(MethodInfo method) => method != null
            && Harmony.GetPatchInfo(method)?.Owners.Any(owner => owner != LivingWorldStartup.HarmonyId) != true;

        private static bool CompatiblePresentation() => Compatible(Choices) && Compatible(ChoicesMoveNext) && Compatible(OpenLetter);

        private static bool StockDigestType(Letter letter) => letter?.GetType() == typeof(StandardLetter)
            && LetterDefOf.NeutralEvent != null && letter.def == LetterDefOf.NeutralEvent;

        internal static void Bind(ChronicleLog log, Letter letter, List<int> ids)
        {
            if (!StockDigestType(letter) || TraceContext.Live?.chronicle != log || LivingWorldMod.PreparingForRemoval
                || !ValidIds(ids) || !Compatible(Expose) || !CompatiblePresentation() || !Compatible(Receive)
                || !Factories.All(Compatible)) return;
            Tags.TryAdd(letter, ids);
        }

        private static bool ValidIds(List<int> ids)
        {
            if (ids == null || ids.Count == 0 || ids.Count > MaxIds || ids.Count % 2 != 0) return false;
            var towns = new HashSet<int>();
            var incidents = new HashSet<int>();
            for (int i = 0; i < ids.Count; i += 2)
                if (ids[i] < 0 || ids[i + 1] < 0 || !towns.Add(ids[i]) || !incidents.Add(ids[i + 1])) return false;
            return true;
        }

        // Loading may be on the serializer's thread. Only touch this receipt and its optional node.
        private static List<int> ReadIds(XmlElement node)
        {
            if (node == null || node.HasAttributes) return null;
            for (XmlNode sibling = node.NextSibling; sibling != null; sibling = sibling.NextSibling)
                if (sibling.Name == SaveTag) return null;
            var ids = new List<int>();
            foreach (XmlNode child in node.ChildNodes)
            {
                if (ids.Count == MaxIds || child is not XmlElement { Name: "li", HasAttributes: false }
                    || child.FirstChild is not XmlText text || text.NextSibling != null || text.Value is not { Length: > 0 and <= 10 } value
                    || !int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int id)) return null;
                ids.Add(id);
            }
            return ValidIds(ids) ? ids : null;
        }

        [HarmonyPatch(typeof(Letter), nameof(Letter.ExposeData))]
        private static class Persist
        {
            private static void Postfix(Letter __instance, bool __runOriginal)
            {
                if (!__runOriginal || !StockDigestType(__instance)) return;
                if (Scribe.mode == LoadSaveMode.Saving && Tags.TryGetValue(__instance, out List<int> ids) && Compatible(Expose))
                    Scribe_Collections.Look(ref ids, SaveTag, LookMode.Value);
                else if (Scribe.mode == LoadSaveMode.LoadingVars)
                {
                    Tags.Remove(__instance);
                    var node = Scribe.loader.curXmlParent?[SaveTag];
                    if (node != null && Compatible(Expose) && ReadIds(node) is { } loaded)
                        Tags.TryAdd(__instance, loaded);
                }
            }
        }

        private static bool IsReceived(Letter receipt) =>
            Find.LetterStack?.LettersListForReading.Any(letter => ReferenceEquals(letter, receipt)) == true
            || Find.Archive?.ArchivablesListForReading.Any(letter => ReferenceEquals(letter, receipt)) == true;

        internal readonly record struct Source(Game Game, LivingWorldComponent Comp, ChronicleLog Log, int RemovalRevision)
        {
            internal bool IsCurrent => Comp != null && Comp == TraceContext.Live && Comp.chronicle == Log && Game == Current.Game
                && RemovalRevision == LivingWorldMod.RemovalRevision && !LivingWorldMod.PreparingForRemoval;

            internal ChronicleEntry Resolve(int townId, int entryId)
            {
                if (!IsCurrent || townId < 0 || entryId < 0) return null;
                var entry = Log?.Get(entryId);
                return entry?.worldObjectId == townId && entry.def == LWChronicleDefOf.LW_SettlementPlundered
                    && !entry.placeName.NullOrEmpty() ? entry : null;
            }

            internal bool TryOpen(int townId, int entryId)
            {
                if (Resolve(townId, entryId) is not { } incident || Find.WindowStack is not { } windows) return false;
                windows.Add(new HistoryDialog(this, incident));
                return true;
            }
        }

        [HarmonyPatch(typeof(StandardLetter), nameof(StandardLetter.Choices), MethodType.Getter)]
        private static class AppendChoices
        {
            private static void Postfix(StandardLetter __instance, bool __runOriginal, ref IEnumerable<DiaOption> __result)
            {
                if (!__runOriginal || __result == null || !StockDigestType(__instance) || !Tags.TryGetValue(__instance, out var ids)
                    || TraceContext.Live is not { } comp || !IsReceived(__instance) || !CompatiblePresentation()) return;
                var source = new Source(Current.Game, comp, comp.chronicle, LivingWorldMod.RemovalRevision);
                __result = __result.Concat(HistoryChoices(__instance, ids, source));
            }
        }

        private static IEnumerable<DiaOption> HistoryChoices(StandardLetter receipt, List<int> ids, Source source)
        {
            if (!CompatiblePresentation()) yield break;
            for (int i = 0; i < ids.Count; i += 2)
            {
                int townId = ids[i], entryId = ids[i + 1];
                if (source.Resolve(townId, entryId) is not { } entry || !IsReceived(receipt)) continue;
                var option = new DiaOption("LW_DigestIncidentChoice".Translate(entry.placeName.Named("TOWN"), entry.DateString.Named("DATE")));
                option.action = () =>
                {
                    if (source.IsCurrent && IsReceived(receipt) && CompatiblePresentation() && source.TryOpen(townId, entryId))
                        option.dialog?.Close();
                };
                yield return option;
            }
        }

        internal sealed class HistoryDialog : Window
        {
            private readonly Source source;
            private readonly int townId, entryId;
            private int builtRevision = -1;
            private ChronicleEntry[] rows;
            private Vector2 scroll;

            internal HistoryDialog(Source source, ChronicleEntry incident)
            {
                this.source = source;
                townId = incident.worldObjectId;
                entryId = incident.id;
                optionalTitle = "LW_DigestIncidentTitle".Translate(incident.placeName);
                doCloseX = true;
                forcePause = true;
                absorbInputAroundWindow = true;
            }

            public override Vector2 InitialSize => new Vector2(680f, 460f);

            internal IReadOnlyList<ChronicleEntry> Rows
            {
                get
                {
                    if (source.Resolve(townId, entryId) is not { } selected) return System.Array.Empty<ChronicleEntry>();
                    if (rows == null || rows[0] != selected || builtRevision != source.Log.Revision)
                    {
                        rows = source.Log.entries.Where(e => e != null && e.worldObjectId == townId && e.id != entryId
                                && e.defName is "LW_SettlementPlundered" or "LW_AttackRepelled" or "LW_SettlementCaptured"
                                    or "LW_SettlementReclaimed" or "LW_SettlementRazed")
                            .OrderByDescending(e => e.ticksAbs).ThenByDescending(e => e.id).Prepend(selected).ToArray();
                        builtRevision = source.Log.Revision;
                    }
                    return rows;
                }
            }

            internal static GlobalTargetInfo JumpTarget(ChronicleEntry entry)
            {
                if (LivingWorldComponent.WorldObjectById(entry.worldObjectId) is Settlement { Spawned: true } town
                    && Territory.LayerOf(town.Tile) != null) return town;
                return Territory.LayerOf(entry.tile) != null ? new GlobalTargetInfo(entry.tile) : GlobalTargetInfo.Invalid;
            }

            public override void DoWindowContents(Rect rect)
            {
                var current = Rows;
                if (current.Count == 0)
                {
                    Widgets.Label(rect, "LW_DigestIncidentUnavailable".Translate());
                    return;
                }

                const float rowHeight = 46f;
                Text.Font = GameFont.Small;
                float width = rect.width - 16f;
                float firstHeight = Mathf.Max(rowHeight, Text.CalcHeight(current[0].text, width - 20f) + 22f);
                var view = new Rect(0f, 0f, width, firstHeight + (current.Count - 1) * rowHeight);
                Widgets.BeginScrollView(rect, ref scroll, view);
                if (scroll.y < firstHeight)
                    Page_News.DrawEntry(new Rect(0f, 0f, width, firstHeight - 2f), current[0], 0, fullText: true, jumpTarget: JumpTarget(current[0]));
                int first = Mathf.Max(1, 1 + Mathf.FloorToInt((scroll.y - firstHeight) / rowHeight));
                for (int i = first; i < current.Count; i++)
                {
                    float y = firstHeight + (i - 1) * rowHeight;
                    if (y >= scroll.y + rect.height) break;
                    Page_News.DrawEntry(new Rect(0f, y, width, rowHeight - 2f), current[i], i, jumpTarget: JumpTarget(current[i]));
                }
                Widgets.EndScrollView();
            }
        }
    }
}
