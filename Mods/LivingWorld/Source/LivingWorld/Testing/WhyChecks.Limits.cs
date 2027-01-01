using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;
using RimWorld;
using Verse;

namespace LivingWorld.Testing;

internal static partial class WhyChecks
{
    private static readonly List<int> decisions = new();
    private static int firstLetter, lastLetter;
    private static bool limitsReloaded;

    // Share the retaliation slot. Restore the original log and reasons for the main save's declaration.
    private static void SaveLimits(LivingWorldComponent comp)
    {
        ChronicleLog.State log = comp.chronicle.Snapshot();
        WhyStore store = comp.lw_why;
        var letters = new List<StandardLetter>();
        try
        {
            comp.lw_why = new WhyStore { since = int.MinValue };
            void Record(int i)
            {
                var e = comp.chronicle.Record(LWChronicleDefOf.LW_WarDeclared, $"Decision {i}", silent: true);
                decisions.Add(e.id);
                WhyDraft draft = Why.Begin();
                for (int j = 0; j < 6; j++) draft.Add(WhyKind.Home, name: $"Town {i}/{j}");
                WhyRecord record = draft.Commit(e);
                Expect(record != null && record.ticks == e.ticksAbs && record.facts.Count == (i < 200 ? 2 : 5), $"decision {i} on its tick");
            }
            int Link(int i)
            {
                var l = (StandardLetter)LetterMaker.MakeLetter($"Decision {i}", "Decision", LetterDefOf.NeutralEvent);
                letters.Add(l);
                Find.LetterStack.ReceiveLetter(l);
                Why.LinkLetter(l, decisions[i]);
                Expect(Why.Answer(l)?.Contains($"Town {i}/0") == true, $"letter for decision {i} never linked");
                return l.ID;
            }
            using (var history = SimClock.History(-GenDate.TicksPerYear))
                for (int i = 0; i < 200; i++)
                {
                    history.SetOffset(-GenDate.TicksPerYear + i);
                    Record(i);
                }
            firstLetter = Link(0);
            for (int i = 200; i <= 400; i++) Record(i);
            lastLetter = Link(400);
            CheckLimits(comp);
            GameDataSaveLoader.SaveGame(Slot);
            var xml = XDocument.Load(GenFilePaths.FilePathForSavedGame(Slot)).Root.Element("game").Element("world").Element("components")
                .Elements("li").Single(x => (string)x.Attribute("Class") == typeof(LivingWorldComponent).FullName);
            var records = xml.Element("lw_why").Element("records").Elements("li").ToList();
            Expect(records.Select(x => (int)x.Element("id")).SequenceEqual(decisions.Skip(1)), "saved records are not the newest 400");
            Expect(records.Select((x, i) => x.Element("f").Elements("li").Select(f => (string)f.Element("n"))
                .SequenceEqual(Facts(i + 1))).All(ok => ok), "wrong facts in the save");
            var ids = xml.Element("chronicle").Element("entries").Elements("li").Select(x => (int?)x.Element("id") ?? 0).ToHashSet();
            Expect(decisions.All(ids.Contains), "the Chronicle pruned a fixture decision before the save");
        }
        finally
        {
            foreach (Letter l in letters) Find.LetterStack.RemoveLetter(l);
            comp.chronicle.Restore(log);
            comp.lw_why = store;
        }
    }

    private static IEnumerable<string> Facts(int i) => Enumerable.Range(0, i < 200 ? 2 : 5).Select(j => $"Town {i}/{j}");

    private static void CheckLimits(LivingWorldComponent comp)
    {
        Expect(decisions.Distinct().Count() == 401 && decisions.All(id => comp.chronicle.Get(id) != null), "need 401 distinct retained entries");
        Expect(comp.lw_why.records.Select(r => r.id).SequenceEqual(decisions.Skip(1)), "wrong decision evicted");
        Expect(comp.lw_why.records.Select((r, i) => r.ticks == comp.chronicle.Get(r.id)?.ticksAbs
            && r.facts.Select(f => f.name).SequenceEqual(Facts(i + 1))).All(ok => ok), "wrong tick or facts after culling");
        var letters = Find.LetterStack.LettersListForReading.OfType<StandardLetter>();
        var first = letters.Single(l => l.ID == firstLetter);
        var last = letters.Single(l => l.ID == lastLetter);
        Expect(!Offers(first) && Why.Answer(first) == null && Offers(last) && Why.Answer(last)?.Contains("Town 400/0") == true
            && Why.Answer(last) == Why.Answer(comp.chronicle.Get(decisions.Last())), "a letter points at another decision");
    }

    private static void ReadLimits()
    {
        CheckLimits(LivingWorldComponent.Instance);
        limitsReloaded = true;
    }
}
