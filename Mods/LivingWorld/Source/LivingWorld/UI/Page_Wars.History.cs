using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    public partial class Page_Wars
    {
        private readonly ConditionalWeakTable<World, EndingIndex> endings = new();

        internal static string CauseText(War war) => (string.IsNullOrWhiteSpace(war.cause)
            ? "LW_WarCause_Unknown".Translate().Resolve() : war.cause).CapitalizeFirst();

        /// <summary>The war's row tooltip: the two peoples, the cause, when it started (declared only when the chronicle records a declaration of this very pair), the declaration as the chronicle told it, each side's grudge now.</summary>
        internal static string WarTip(LivingWorldComponent comp, War w)
        {
            var lines = new List<string>
            {
                "LW_WarTip_Pair".Translate(w.nameA, w.nameB).Resolve(),
                "LW_WarTip_Cause".Translate(CauseText(w)).Resolve(),
            };
            bool joined = FactionProfile.IsJoinWar(comp, w);
            // A joined war carries the declaration of the war it joined: that text is about another pair. A start under
            // another pair's declaration is this war's own ambiguity: "Started", never that pair's quote. A neutral
            // start (LW_WarBegan, no declarer named) is this war's own record and is quoted as such.
            ChronicleEntry declared = !joined && w.chronicleId >= 0
                ? comp.chronicle?.entries?.Find(e => e != null && e.id == w.chronicleId
                    && e.defName is "LW_WarDeclared" or "LW_WarBegan" && !string.IsNullOrWhiteSpace(e.text) && w.Between(e.factionA, e.factionB))
                : null;
            lines.Add(w.ancient ? "LW_WarTip_Ancient".Translate().Resolve()
                : declared is { defName: "LW_WarDeclared" } ? "LW_WarTip_Declared".Translate(FactionProfile.DateAt(w.startTicks)).Resolve()
                : "LW_WarTip_Started".Translate(FactionProfile.DateAt(w.startTicks)).Resolve());
            if (joined) lines.Add("LW_WarTip_Joined".Translate().Resolve());
            if (declared != null) lines.Add("LW_WarTip_Quote".Translate(declared.text).Resolve());
            void Grudge(int holderId, string holderName, int otherId, string otherName)
            {
                if (comp.ExistingStateFor(comp.FactionById(holderId)) is not { } state) return;
                foreach (Grievance g in state.grievances)
                    if (g.otherFactionId == otherId && g.amount >= 5f && !g.reason.NullOrEmpty())
                        lines.Add("LW_WarTip_Grudge".Translate(holderName, otherName, g.reason).Resolve());
            }
            Grudge(w.factionA, w.nameA, w.factionB, w.nameB);
            Grudge(w.factionB, w.nameB, w.factionA, w.nameA);
            lines.Add("LW_WarTip_Profile".Translate().Resolve());
            return string.Join("\n", lines);
        }

        internal (string text, bool hasAccount) EndingLine(War card)
        {
            var (war, account, closedAt) = ReadEnding(card);
            if (war == null) return default;
            if (account == null)
                return ((card.Active ? "LW_WarHistory_PreviousDate" : "LW_WarHistory_Date")
                    .Translate(GenDate.DateFullStringAt(closedAt, Vector2.zero)).Resolve(), false);
            return ((card.Active ? "LW_WarHistory_PreviousAccount" : "LW_WarHistory_Account")
                .Translate(account.DateString, account.text).Resolve(), true);
        }

        internal (War war, ChronicleEntry account, long closedAt) ReadEnding(War card)
        {
            var comp = TraceContext.Live;
            if (comp?.wars is not { } wars || card == null || !ValidPair(card.factionA, card.factionB)) return default;
            return FindEnding(card, wars, comp.chronicle, endings.GetValue(comp.world, static _ => new EndingIndex()),
                (long)SimClock.TicksAbs - SimClock.Now);
        }

        private static (War war, ChronicleEntry account, long closedAt) FindEnding(War card, IReadOnlyList<War> wars,
            ChronicleLog log, EndingIndex index, long landingOffset)
        {
            War war = card.Active
                ? wars.Where(w => w != null && w.ended && w.Between(card.factionA, card.factionB)
                    && w.id < card.id && w.startTicks <= w.endTicks && w.endTicks <= card.startTicks)
                    .MaxBy(w => (w.endTicks, w.id))
                : card;
            if (war == null || war.startTicks > war.endTicks) return default;
            long closedAt = war.endTicks + landingOffset;
            if (log == null || war.chronicleId < 0) return (war, null, closedAt);

            // A peace and the next declaration can share a tick and a cause.
            int? nextId = wars.Where(w => w != null && w.id > war.id && w.Between(war.factionA, war.factionB))
                .Select(w => (int?)w.id).Min();
            return (war, index.Find(log, war, closedAt, nextId), closedAt);
        }

        private static bool ValidPair(int a, int b) => a >= 0 && b >= 0 && a != b;

        private sealed class EndingIndex
        {
            private readonly Dictionary<(int, int, int), List<ChronicleEntry>> byPairAndCause = new();
            private readonly System.WeakReference<ChronicleLog> source = new(null);
            private int revision;

            internal ChronicleEntry Find(ChronicleLog log, War war, long closedAt, int? nextId)
            {
                if (!source.TryGetTarget(out ChronicleLog cached) || cached != log || revision != log.Revision)
                {
                    byPairAndCause.Clear();
                    if (log.entries != null)
                        foreach (ChronicleEntry entry in log.entries)
                        {
                            if (entry == null || entry.causeId < 0 || !ValidPair(entry.factionA, entry.factionB)
                                || entry.defName is not ("LW_PeaceMade" or "LW_WarEnded") || string.IsNullOrWhiteSpace(entry.text)) continue;
                            var key = Key(entry.factionA, entry.factionB, entry.causeId);
                            if (!byPairAndCause.TryGetValue(key, out var matches))
                                byPairAndCause.Add(key, matches = new List<ChronicleEntry>());
                            matches.Add(entry);
                        }
                    source.SetTarget(log);
                    revision = log.Revision;
                }
                return byPairAndCause.TryGetValue(Key(war.factionA, war.factionB, war.chronicleId), out var candidates)
                    ? candidates.Where(e => e.ticksAbs == closedAt && e.id > war.id && (!nextId.HasValue || e.id < nextId.Value))
                        .MaxBy(e => e.id)
                    : null;
            }

            private static (int, int, int) Key(int a, int b, int cause) => (Math.Min(a, b), Math.Max(a, b), cause);
        }
    }
}
