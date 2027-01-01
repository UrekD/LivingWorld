using System;
using System.Linq;
using System.Xml.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing;

internal static partial class UpgradeChecks
{
    private static void OldEvents(XElement game, XElement c, bool declaration)
    {
        LivingWorldComponent comp = LivingWorldComponent.Instance;
        var entries = c.Element("chronicle").Element("entries").Elements("li").ToList();
        Case("dated-events", entries.Count == comp.chronicle.entries.Count && entries.Select(x => (int?)x.Element("t") ?? 0).Distinct().Count() > 1
            && (declaration || entries.Any(x => x.Element("place") != null) && entries.Any(x => x.Element("cause") != null)), $"{entries.Count} events");
        foreach (XElement row in entries)
        {
            int id = (int?)row.Element("id") ?? 0;
            ChronicleEntry e = comp.chronicle.Get(id);
            int Field(string key) => (int?)row.Element(key) ?? -1;
            var tile = row.Element("tile") == null ? PlanetTile.Invalid : PlanetTile.FromString(row.Element("tile").Value);
            if (e == null || e.ticksAbs != ((int?)row.Element("t") ?? 0) || e.defName != (string)row.Element("def")
                || e.text != (string)row.Element("text") || e.placeName != (string)row.Element("place") || e.tile != tile
                || e.worldObjectId != Field("wo") || e.factionA != Field("fa") || e.factionB != Field("fb") || e.causeId != Field("cause"))
                Fail("old-event", $"changed entry {id}");
        }
        bool NoFall() => comp.lw_colonyEnds.NullOrEmpty() && !comp.chronicle.entries.Any(e => e.defName == "LW_ColonyFell")
            && !comp.legends.Any(l => l.kind == LegendKind.Fall && l.factionA == Faction.OfPlayer.loadID);
        Case("old-fall", NoFall(), "no colony fall on load");
        if (!declaration) return;
        var marker = game.Element("world").Element("worldObjects").Element("worldObjects").Elements("li")
            .Single(x => (string)x.Element("def") == "AbandonedSettlement");
        Case("old-home", LivingWorldComponent.WorldObjectById((int)marker.Element("ID")) is AbandonedSettlement, "abandoned settlement remains");
        var stack = game.Element("letterStack").Element("letters").Elements("li").Select(x => x.Value).ToHashSet();
        var letters = game.Element("history").Element("archive").Element("archivables").Elements("li")
            .Where(x => (string)x.Attribute("Class") == "StandardLetter" && stack.Contains("Letter_" + ((int?)x.Element("ID") ?? 0)));
        var pair = (from w in c.Element("wars").Elements("li")
                    where (string)w.Element("ended") != "True" && w.Element("chronicleId") != null
                    from e in entries where (string)e.Element("def") == "LW_WarDeclared" && (int)e.Element("id") == (int)w.Element("chronicleId")
                    from l in letters where l.Element("text").Value.Contains(e.Element("text").Value)
                    select (war: w, entry: e, letter: l)).First();
        War war = comp.wars.Single(w => w.id == (int)pair.war.Element("id"));
        var entry = comp.chronicle.Get((int)pair.entry.Element("id"));
        Case("old-war", war.Active && war.factionA == (int)pair.war.Element("a") && war.factionB == (int)pair.war.Element("b")
            && war.cause == (string)pair.war.Element("cause") && war.chronicleId == entry.id && war.playerSide == -1 && war.sideLetterId == -1, $"war {war.id}");
        var grudge = c.Element("factionStates").Elements("li").Single(x => (int)x.Element("factionId") == war.factionB)
            .Element("grievances").Elements("li").First(x => (int)x.Element("other") == war.factionA && (float)x.Element("amount") > 0);
        Case("old-grudge", comp.factionStates.Single(s => s.factionId == war.factionB).grievances.Any(g => g.otherFactionId == war.factionA
            && g.reason == (string)grudge.Element("reason") && g.amount == (float)grudge.Element("amount")
            && g.sinceTicks == ((int?)grudge.Element("since") ?? 0)), $"defender {war.factionB}");
        StandardLetter letter = Find.LetterStack.LettersListForReading.OfType<StandardLetter>().Single(l => l.ID == ((int?)pair.letter.Element("ID") ?? 0));
        const string answer = "Not recorded before 0.22.";
        Case("old-declaration", letter.Text.RawText == (string)pair.letter.Element("text") && Sides.Options(letter) == null
            && Why.Answer(entry) == answer, $"letter {letter.ID}, entry {entry.id}");
        letter.OpenLetter();
        var window = Find.WindowStack.WindowOfType<Dialog_NodeTreeWithFactionInfo>();
        try
        {
            var node = (DiaNode)AccessTools.Field(typeof(Dialog_NodeTree), "curNode").GetValue(window);
            var why = node.options.SingleOrDefault(o => Traverse.Create(o).Field("text").GetValue<string>() == "LW_Why_Button".Translate().Resolve());
            Case("old-letter-why", why?.link != null && why.link.text.Resolve() == answer, $"letter {letter.ID}: {why?.link?.text.Resolve() ?? "missing Why?"}");
        }
        finally { window?.Close(doCloseSound: false); }
        AutoTest.AfterReload.Add(() => Case("old-home-reload", LivingWorldComponent.Instance.lw_colonyEnds.NullOrEmpty()
            && !LivingWorldComponent.Instance.chronicle.entries.Any(e => e.defName == "LW_ColonyFell"), "no retroactive fall after playing on"));
    }
}
