using System.Linq;
using System.Xml.Linq;
using Verse;

namespace LivingWorld.Testing;

/// <summary>Older worlds mark where the Why? records begin. A world that already has records must keep them and the original boundary.</summary>
internal static partial class UpgradeChecks
{
    private static void RegisterWhy()
    {
        XElement saved;
        try { saved = SavedComponent(AutoTest.LoadSaveName)?.Element("lw_why"); }
        catch (System.Exception e) { Fail("why-field", "the old save's component could not be read: " + e.Message); return; }
        AutoTest.OnBegin.Add(() =>
        {
            var comp = LivingWorldComponent.Instance;
            Case("why-field", comp.lw_why != null, saved == null ? "first load with records" : "saved Why? store");
            if (comp.lw_why == null) return;
            int since = comp.lw_why.since; // set by the load itself, not by this question
            int sinceId = comp.lw_why.sinceId;
            if (saved == null)
            {
                Case("why-since", since != int.MinValue && since != -1, $"since={since}: a loaded old world must mark its past as older than the records");
                Case("why-since-id", sinceId > 0 && sinceId <= comp.IdHighWater, $"sinceId={sinceId}: the load did not mark which entries of its own tick are old");
            }
            else
            {
                // Worlds born in 0.22 store int.MinValue and omit sinceId (default -1).
                Case("why-since", since == (int?)saved.Element("since"), $"since={since}, saved={saved.Element("since")?.Value}");
                Case("why-since-id", sinceId == ((int?)saved.Element("sinceId") ?? -1), $"sinceId={sinceId}, saved={saved.Element("sinceId")?.Value ?? "-1"}");
                var records = saved.Element("records")?.Elements("li").ToList() ?? [];
                Case("why-records", records.All(x => comp.lw_why.records.Any(r => r.id == (int?)x.Element("id")
                    && r.ticks == ((int?)x.Element("t") ?? 0) && r.link == ((int?)x.Element("l") ?? -1)
                    && r.facts.Count == (x.Element("f")?.Elements("li").Count() ?? 0))),
                    $"saved records={records.Count}, loaded={comp.lw_why.records.Count}");
            }
            int older = 0, notRecorded = 0, invented = 0, silent = 0;
            bool Old(ChronicleEntry e) => e.ticksAbs < since || e.ticksAbs == since && e.id < sinceId;
            foreach (ChronicleEntry e in comp.chronicle.entries.Where(Old))
            {
                string answer = Why.Answer(e);
                bool explained = e.defName is "LW_WarDeclared" or "LW_JoinedWar" or "LW_RulerVow" or "LW_RulerNewGoal" or "LW_WarBandMarches" or "LW_RaidingPartyMarches";
                if (explained) older++;
                if (explained && answer == "LW_Why_NotRecorded".Translate().Resolve()) notRecorded++;
                else if (explained) invented++;
                else if (answer == null) silent++;
                else invented++;
            }
            if (older == 0 && invented == 0 && AutoTest.LoadSaveName != "war21") Info("why-old-tellings", "no explained events in this input");
            else Case("why-old-tellings", older > 0 && older == notRecorded && invented == 0, $"older explained tellings={older}, not recorded={notRecorded}, answered otherwise={invented}, unexplained without a button={silent}");
            Case("why-since-load", since <= SimClock.TicksAbs && comp.chronicle.entries.All(e => Old(e) || Why.Answer(e) != "LW_Why_NotRecorded".Translate().Resolve()), $"since={since}, now={SimClock.TicksAbs}: a telling after the load answers Not recorded");
            Case("why-nothing-invented", comp.lw_why.records.All(r => comp.chronicle.Get(r.id) is { } e && !Old(e)), "a record for an entry older than the records");
        });
    }
}
