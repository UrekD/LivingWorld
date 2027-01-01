using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.Grammar;

namespace LivingWorld.Testing
{
    /// <summary>
    /// Plan "compat" (specs/compat-wave-c.md): the cases for the mods that overlap Living World most (KCSG's cases live in the plan "townmaps"). Every group whose mod is active runs;
    /// faction naming, the adapters, the twin types and the upstream filters run everywhere. A group is required when its package is active and then its adapter must be ready.
    /// Ends with <c>[LivingWorld:compat] cases=ran/expected groups=[...] skipped=[...]</c>: a problem, or an active group short of its cases, fails the run. A case may skip itself
    /// only for a reason it names (no fixture the world could give); a missing API of an active mod is a problem.
    /// </summary>
    public static partial class CompatChecks
    {
        private const string WTag = "[LivingWorld:compat] ";

        private static readonly List<string> wcProblems = new List<string>();
        private static readonly List<string> wcSkipped = new List<string>();
        private static int wcRan, wcExpected;
        // The vehicle caravan made before the save (case v6), checked after the reload.
        private static int v6CaravanId = -1;
        private static string v6ColonistId, v6Note;
        private static bool v6Made;
        private static bool v6Checked;

        private static void RegisterWaveC()
        {
            AutoTest.BeforeSave.Add(WaveBeforeSave);
            AutoTest.BeforeSave.Add(() =>
            {
                if (MercenariesCompat.Active && MfmMarches(capture: true) is string skip) wcProblems.Add("compat (m2): " + skip);
            });
            AutoTest.BeforeSave.Add(RuntimeIdBeforeSave);
            AutoTest.AfterReload.Add(WaveAfterReload);
            AutoTest.AfterReload.Add(MfmAfterReload);
            AutoTest.AfterReload.Insert(0, RuntimeIdAfterReload);
            AutoTest.Checks.Add(WaveChecks);
        }

        private static void WChk(string c, bool ok, string what)
        {
            if (!ok) wcProblems.Add($"compat ({c}): {what}");
        }

        private static IEnumerable<string> WaveChecks()
        {
            var groups = new List<string> { "everywhere" };
            var skippedGroups = new List<string>();
            void Group(string name, bool required, string notActive)
            {
                if (required) groups.Add(name);
                else skippedGroups.Add($"{name}: {notActive}");
            }
            bool classical = ModsConfig.IsActive("oskarpotocki.vfe.classical");
            Group("classical", classical, "VFE Classical not active");
            Group("gl", LandformsCompat.Expected, "Geological Landforms not active");
            Group("vf", VehiclesCompat.Expected, "Vehicle Framework not active");
            Group("har", HarCompat.Expected, "Humanoid Alien Races not active");
            WaveDGroupsE1(Group);
            WaveDGroupsE2(Group);
            var cases = new List<(string group, string name, Func<string> body)>
            {
                ("everywhere", "a1", A1), ("everywhere", "n1", N1), ("everywhere", "n2", N2), ("everywhere", "n3", N3), ("everywhere", "n4", N4), ("everywhere", "n5", N5),
                ("everywhere", "g3", G3), ("everywhere", "u1", () => U(1)), ("everywhere", "u2", () => U(2)), ("everywhere", "u3", () => U(3)), ("everywhere", "u4", () => U(4)),
                ("everywhere", "u5", () => U(5)), ("everywhere", "u6", () => U(6)), ("everywhere", "u7", () => U(7)), ("everywhere", "u8", () => U(8)), ("everywhere", "k6f", K6F),
                ("everywhere", "p1", PerfLogForeignInvokerCase), ("everywhere", "f1", ScatterFinalizerOwnershipCase),
                ("everywhere", "ep1", VeteranPoolCase), ("everywhere", "dti1", DynamicTradeCase), ("everywhere", "rm1", ReturneeCase),
                ("everywhere", "u19", VehiclePathTaskCase),
                ("everywhere", "u20", RoamRaceCase),
                ("everywhere", "rc1", RuntimeStartupCase), ("everywhere", "rc10a", RuntimeChronicleCase),
                ("everywhere", "rc8", RuntimeTileCase),
                ("everywhere", "rc3", RuntimePawnIngressCase),
                ("everywhere", "rcDaily", RuntimeDailyCase),
                ("everywhere", "rc11", RuntimeTraceEntryCase), ("everywhere", "rc12", RuntimeTraceBudgetCase),
                ("classical", "n6", N6),
                ("gl", "g1", G1), ("gl", "g2", G2),
                ("vf", "v1", V1), ("vf", "v2", V2), ("vf", "v3", V3), ("vf", "v4", V4), ("vf", "v5", V5), ("vf", "v6", V6),
                ("har", "h1", H1), ("har", "h2", H2),
            };
            WaveDCasesE1(cases);
            WaveDCasesE2(cases);
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            comp?.RebuildIndexes(seedMissing: true);
            foreach ((string group, string name, Func<string> body) in cases)
            {
                if (!groups.Contains(group)) continue;
                wcExpected++;
                int before = wcProblems.Count, errors = AutoTest.ErrorCount;
                string skip = null;
                bool completed = false;
                try
                {
                    skip = body();
                    completed = true;
                }
                catch (Exception e)
                {
                    wcProblems.Add($"compat ({name}): {e.GetType().Name}: {e.Message}\n{e.StackTrace}");
                }
                // An error logged while the case ran (a catch of ours that logs and carries on, a seam that throws) is its failure, whatever its asserts read.
                if (AutoTest.ErrorCount != errors) wcProblems.Add($"compat ({name}): {AutoTest.ErrorCount - errors} errors were logged while it ran (first: {string.Join(" | ", AutoTest.FirstErrors.Skip(errors).Take(1))})");
                if (skip != null) wcSkipped.Add($"{name} ({skip})");
                // A failed check still counts as a case that reached the end of its body.
                else if (completed) wcRan++;
                Log.Message($"{WTag}{name}: {(wcProblems.Count != before ? "FAIL" : skip != null ? "SKIP (" + skip + ")" : "PASS")} errors+{AutoTest.ErrorCount - errors}");
                if (skip != null && !SkipAllowed(name, skip)) wcProblems.Add($"compat ({name}): skipped for '{skip}', which is not a skip the spec allows for this case");
            }
            Log.Message($"{WTag}cases={wcRan}/{wcExpected} groups=[{string.Join(", ", groups)}] skipped=[{string.Join("; ", skippedGroups.Concat(wcSkipped))}]");
            if (wcRan + wcSkipped.Count < wcExpected) wcProblems.Add($"compat: {wcRan} cases ran and {wcSkipped.Count} skipped of {wcExpected} expected: {wcExpected - wcRan - wcSkipped.Count} did not reach their end");
            return wcProblems;
        }

        /// <summary>
        /// The skips the spec allows (decision 11): v4 when the world has no camp to besiege with, h1 when no weapon qualifies, h2 without Biotech. Any other skip means a group that
        /// is active ran short of its cases (a world without a free tile beside the colony, a vehicle def whose type changed), and that is a problem.
        /// </summary>
        private static bool SkipAllowed(string name, string skip)
        {
            switch (name)
            {
                case "v4": return skip == "sieges are off" || skip == "no hostile faction with a town" || skip == "no town to besiege";
                case "h1": return skip == "no Industrial ranged candidate within the cap";
                case "h2": return skip == "Biotech is not active";
                // rc11/rc12: the PerfLog observer is a Harmony-wrapped witness; hosts that cannot generate its replacement wrapper
                // leave the probe fail-open (BindFailed), so the witness precondition is unmet and the case skips rather than fails.
                case "rc11": case "rc12": return skip == "host Harmony cannot generate the PerfLog observer wrapper";
                default:
                    bool allowed = false;
                    WaveDSkipE1(name, skip, ref allowed);
                    WaveDSkipE2(name, skip, ref allowed);
                    return allowed;
            }
        }

        // ---- a1: the adapters ----

        private static bool PatchedByUs(MethodBase m)
        {
            Patches p = m == null ? null : Harmony.GetPatchInfo(m);
            return p != null && p.Prefixes.Concat(p.Postfixes).Concat(p.Finalizers).Any(x => x.owner == LivingWorldStartup.HarmonyId);
        }

        /// <summary>The four adapters: an active mod's is ready (else a problem naming what is missing); an absent mod's is not, and none of its targets carries a patch of ours.</summary>
        private static string A1()
        {
            void Adapter(string name, bool expected, bool active, string missing, params MethodBase[] targets)
            {
                if (expected) WChk("a1", active, $"{name} is active but its adapter is not ready (missing: {missing ?? "nothing named"})");
                else
                {
                    WChk("a1", !active, $"{name} is not active but its adapter reads as ready");
                    foreach (MethodBase t in targets)
                        WChk("a1", !PatchedByUs(t), $"{name} is not active but {t.DeclaringType?.Name}.{t.Name} carries a patch of ours");
                }
                if (expected && active)
                    foreach (MethodBase t in targets)
                        WChk("a1", PatchedByUs(t), $"{name}: {t.DeclaringType?.Name}.{t.Name} carries no patch of ours");
            }
            MethodBase Declared(string type, string method, params Type[] args)
            {
                Type t = AccessTools.TypeByName(type);
                return t == null ? null : AccessTools.DeclaredMethod(t, method, args);
            }
            MethodBase[] Found(params MethodBase[] list) => list.Where(m => m != null).ToArray();
            Adapter("Vanilla Expanded Framework (KCSG)", KcsgCompat.Expected, KcsgCompat.Active, KcsgCompat.Missing,
                Found(Declared("KCSG.GenStep_Settlement", "ScatterAt", typeof(IntVec3), typeof(Map), typeof(GenStepParams), typeof(int)),
                      Declared("KCSG.SymbolResolver_Settlement", "Resolve", typeof(RimWorld.BaseGen.ResolveParams))));
            Adapter("Geological Landforms", LandformsCompat.Expected, LandformsCompat.Active, LandformsCompat.Missing,
                Found(Declared("GeologicalLandforms.GraphEditor.NodeUIMapIncidents", "CanHaveIncidentNow", typeof(IncidentWorker))));
            Adapter("Vehicle Framework", VehiclesCompat.Expected, VehiclesCompat.Active, VehiclesCompat.Missing);
            Adapter("Humanoid Alien Races", HarCompat.Expected, HarCompat.Active, HarCompat.Missing);
            return null;
        }

        // ---- n: faction names ----

        /// <summary>A pack of rules built in code (no def file): the strings are parsed as a def's would be.</summary>
        private static RulePackDef TestPack(string defName, params string[] rules)
        {
            var pack = new RulePackDef { defName = defName };
            var rp = new RulePack();
            Traverse.Create(rp).Field("rulesStrings").SetValue(rules.ToList());
            rp.PostLoad();
            Traverse.Create(pack).Field("rulePack").SetValue(rp);
            return pack;
        }

        private static FactionDef SplittableDef(Func<FactionDef, bool> where = null) =>
            DefDatabase<FactionDef>.AllDefsListForReading.Where(d => Rebellion.CanSplit(d) && d.factionNameMaker != null && (where == null || where(d)))
                .OrderBy(d => d.defName == "OutlanderCivil" ? 0 : 1).ThenBy(d => d.defName).FirstOrDefault();

        /// <summary>A faction made the way Living World makes them, taken out of the world again (and its leader and the ideos it alone held) with <see cref="DropFaction"/>.</summary>
        private static Faction MakeFaction(FactionDef def, List<Faction> made)
        {
            Faction f = Rebellion.CreateFaction(def);
            made.Add(f);
            return f;
        }

        private static void DropFaction(Faction f)
        {
            if (f == null) return;
            Pawn leader = f.leader;
            List<Ideo> ideos = f.ideos?.AllIdeos?.ToList();
            f.temporary = true;
            MethodInfo remove = AccessTools.Method(typeof(FactionManager), "Remove", new[] { typeof(Faction) });
            remove?.Invoke(Find.FactionManager, new object[] { f });
            if (leader != null && Find.WorldPawns.Contains(leader)) Find.WorldPawns.RemoveAndDiscardPawnViaGC(leader);
            if (ideos != null)
                foreach (Ideo ideo in ideos)
                    if (Find.IdeoManager.IdeosListForReading.Contains(ideo) && ideo != Faction.OfPlayer.ideos?.PrimaryIdeo
                        && !Find.FactionManager.AllFactionsListForReading.Any(o => o.ideos != null && o.ideos.AllIdeos.Contains(ideo)))
                        Find.IdeoManager.Remove(ideo);
            Faiths.TestInvalidate();
        }

        private static void DropFactions(List<Faction> made)
        {
            foreach (Faction f in made) DropFaction(f);
            made.Clear();
        }

        /// <summary>n1: a faction kind with one fixed name: the second faction made is "Testa Republic 2", no error is logged, and the fallback is counted.</summary>
        private static string N1()
        {
            FactionDef def = SplittableDef();
            if (def == null) return "no faction kind that splits and has a name maker";
            RulePackDef original = def.factionNameMaker;
            var made = new List<Faction>();
            int errors = AutoTest.ErrorCount, fallbacks = FactionNaming.StatFallbacks;
            try
            {
                def.factionNameMaker = TestPack("LW_TestNamerN1", "r_name->Testa Republic");
                Faction a = MakeFaction(def, made), b = MakeFaction(def, made);
                WChk("n1", a.Name == "Testa Republic" && b.Name == "Testa Republic 2", $"two factions of a one-name kind are '{a.Name}' and '{b.Name}', expected 'Testa Republic' and 'Testa Republic 2'");
                WChk("n1", AutoTest.ErrorCount == errors, $"{AutoTest.ErrorCount - errors} errors were logged making them");
                WChk("n1", FactionNaming.StatFallbacks > fallbacks, "no fallback was counted");
            }
            finally
            {
                def.factionNameMaker = original;
                DropFactions(made);
            }
            return null;
        }

        /// <summary>n2: <see cref="FactionNaming.EnsureUnique"/>: a taken name is numbered to the first free one; a missing name is the kind's label; a unique one stays.</summary>
        private static string N2()
        {
            FactionDef def = SplittableDef();
            if (def == null) return "no faction kind that splits and has a name maker";
            var made = new List<Faction>();
            try
            {
                Faction a = MakeFaction(def, made), b = MakeFaction(def, made), c = MakeFaction(def, made);
                a.Name = "Zeta Union";
                c.Name = "Zeta Union 2";
                b.Name = "Zeta Union";
                FactionNaming.EnsureUnique(b);
                WChk("n2", b.Name == "Zeta Union 3", $"a name taken, with 'Zeta Union 2' taken too, became '{b.Name}', expected 'Zeta Union 3'");
                c.Name = "Elsewhere";
                b.Name = "Zeta Union";
                FactionNaming.EnsureUnique(b);
                WChk("n2", b.Name == "Zeta Union 2", $"a name taken became '{b.Name}', expected 'Zeta Union 2'");
                b.Name = "Only One Of Its Name";
                FactionNaming.EnsureUnique(b);
                WChk("n2", b.Name == "Only One Of Its Name", $"a unique name became '{b.Name}'");
                string label = def.LabelCap.ToString();
                b.Name = null;
                FactionNaming.EnsureUnique(b);
                WChk("n2", b.HasName && b.Name == label, $"a missing name became '{b.Name}' (named {b.HasName}), expected the kind's label '{label}'");
                a.Name = label;
                b.Name = null;
                FactionNaming.EnsureUnique(b);
                WChk("n2", b.Name == label + " 2", $"a missing name with the label taken became '{b.Name}', expected '{label} 2'");
                b.Name = "";
                FactionNaming.EnsureUnique(b);
                WChk("n2", b.Name == label + " 2", $"an empty name with the label taken became '{b.Name}', expected '{label} 2'");
                // A finite set larger than the default cap: "base" and "base 2" to "base 10000" taken, "base 10001" is free.
                var taken = new HashSet<string> { "Cap Union" };
                for (int i = 2; i <= 10000; i++) taken.Add("Cap Union " + i);
                string beyond = FactionNaming.Numbered("Cap Union", s => !taken.Contains(s), taken.Count + 2);
                WChk("n2", beyond == "Cap Union 10001", $"numbering past 10000 taken names gave '{beyond}', expected 'Cap Union 10001'");
            }
            finally
            {
                DropFactions(made);
            }
            return null;
        }

        /// <summary>n3: <see cref="FactionNaming.Numbered"/> takes the first free number; a deity name that runs out of tries is numbered, not logged.</summary>
        private static string N3()
        {
            var taken = new HashSet<string> { "base" };
            for (int i = 2; i <= 99; i++) taken.Add("base " + i);
            WChk("n3", FactionNaming.Numbered("base", x => !taken.Contains(x)) == "base 100", $"with base and base 2..99 taken the name is '{FactionNaming.Numbered("base", x => !taken.Contains(x))}', expected 'base 100'");
            WChk("n3", FactionNaming.Numbered("base 7", x => !taken.Contains(x)) == "base 100", $"a name that already has a number is numbered from its base: '{FactionNaming.Numbered("base 7", x => !taken.Contains(x))}'");
            WChk("n3", FactionNaming.Numbered("solo", x => x != "solo") == "solo 2", $"a name only its plain form is taken for became '{FactionNaming.Numbered("solo", x => x != "solo")}'");
            // The deity branch, in a scope: one name that nothing accepts.
            FactionDef def = SplittableDef();
            if (def == null) return "no faction kind that splits and has a name maker";
            RulePackDef original = def.factionNameMaker;
            int errors = AutoTest.ErrorCount;
            try
            {
                def.factionNameMaker = TestPack("LW_TestNamerN3", "r_name->Untouched");
                RulePackDef deity = TestPack("LW_TestDeityN3", "r_deityName->Aphrodite");
                string name;
                using (FactionNaming.Scope(def))
                {
                    var request = new GrammarRequest();
                    request.Includes.Add(deity);
                    name = NameGenerator.GenerateName(request, x => x != "Aphrodite", false, "r_deityName", "r_deityName");
                }
                WChk("n3", name == "Aphrodite 2", $"a deity name no validator accepts became '{name}', expected 'Aphrodite 2'");
                WChk("n3", AutoTest.ErrorCount == errors, $"{AutoTest.ErrorCount - errors} errors were logged generating it");
            }
            finally
            {
                def.factionNameMaker = original;
            }
            return null;
        }

        /// <summary>n4 (guard): the scope changes no draw: one name out of a pack of 40 that a validator accepts at its eighth try comes out the same, and the random stream is where it was.</summary>
        private static string N4()
        {
            var rules = new List<string>();
            for (int i = 1; i <= 40; i++) rules.Add($"r_name->Name{i:00}");
            RulePackDef pack = TestPack("LW_TestNamerN4", rules.ToArray());
            var def = new FactionDef { defName = "LW_TestKindN4", factionNameMaker = pack };
            (string name, int next) Draw(bool scoped)
            {
                int calls = 0;
                Rand.PushState(0x4E414D34);
                try
                {
                    string made;
                    if (scoped)
                        using (FactionNaming.Scope(def)) made = NameGenerator.GenerateName(pack, x => ++calls == 8);
                    else made = NameGenerator.GenerateName(pack, x => ++calls == 8);
                    return (made, Rand.Int);
                }
                finally
                {
                    Rand.PopState();
                }
            }
            (string name, int next) outside = Draw(false), inside = Draw(true);
            WChk("n4", outside.name == inside.name && outside.next == inside.next, $"outside the scope the draw is '{outside.name}' then {outside.next}, inside it '{inside.name}' then {inside.next}");
            return null;
        }

        /// <summary>The Resolve calls made for a rule pack (a case-local patch).</summary>
        private static class ResolveCounter
        {
            private const string Id = "UrekD.LivingWorld.test.resolvecount";
            private static RulePackDef pack;
            public static int Count;

            public static IDisposable Count_(RulePackDef p)
            {
                pack = p;
                Count = 0;
                var harmony = new Harmony(Id);
                harmony.Patch(AccessTools.Method(typeof(GrammarResolver), nameof(GrammarResolver.Resolve)), prefix: new HarmonyMethod(typeof(ResolveCounter), nameof(Prefix)));
                return new Undo(() =>
                {
                    harmony.UnpatchAll(Id);
                    pack = null;
                });
            }

            private static void Prefix(GrammarRequest request)
            {
                if (pack != null && request.Includes.Contains(pack)) Count++;
            }
        }

        private sealed class Undo : IDisposable
        {
            private Action undo;

            public Undo(Action undo) => this.undo = undo;

            public void Dispose()
            {
                undo?.Invoke();
                undo = null;
            }
        }

        /// <summary>n5: a name that is taken: vanilla's ten draws of 150 tries and no eleventh, then the number comes from EnsureUnique (the draw count is vanilla's).</summary>
        private static string N5()
        {
            FactionDef def = SplittableDef();
            if (def == null) return "no faction kind that splits and has a name maker";
            RulePackDef original = def.factionNameMaker;
            var made = new List<Faction>();
            int errors = AutoTest.ErrorCount;
            try
            {
                const string name = "Testa Republic Union"; // 20 characters: NewGeneratedFaction keeps it (no eleventh draw)
                RulePackDef pack = TestPack("LW_TestNamerN5", "r_name->" + name);
                def.factionNameMaker = pack;
                Faction holder = MakeFaction(def, made);
                WChk("n5", holder.Name == name && name.Length == 20, $"the first faction is '{holder.Name}', expected '{name}'");
                Faction f;
                int calls;
                using (ResolveCounter.Count_(pack))
                {
                    f = MakeFaction(def, made);
                    calls = ResolveCounter.Count;
                }
                WChk("n5", calls == 1500, $"{calls} name draws were made for a taken name, expected 1500 (ten of 150, no eleventh)");
                WChk("n5", f.Name == name + " 2", $"the second faction is '{f.Name}', expected '{name} 2'");
                WChk("n5", AutoTest.ErrorCount == errors, $"{AutoTest.ErrorCount - errors} errors were logged");
            }
            finally
            {
                def.factionNameMaker = original;
                DropFactions(made);
            }
            return null;
        }

        /// <summary>n6: VFE Classical's republics, one fixed name each: two factions of the kind are distinct and log nothing.</summary>
        private static string N6()
        {
            FactionDef def = DefDatabase<FactionDef>.AllDefsListForReading.FirstOrDefault(d => d.factionNameMaker?.defName == "VFEC_NamerFactionWestern");
            if (def == null)
            {
                WChk("n6", false, "VFE Classical is active but no faction kind uses VFEC_NamerFactionWestern");
                return null;
            }
            var made = new List<Faction>();
            int errors = AutoTest.ErrorCount;
            try
            {
                Faction a = MakeFaction(def, made), b = MakeFaction(def, made);
                WChk("n6", a.Name != b.Name && !a.Name.NullOrEmpty() && !b.Name.NullOrEmpty(), $"two republics are '{a.Name}' and '{b.Name}'");
                WChk("n6", AutoTest.ErrorCount == errors, $"{AutoTest.ErrorCount - errors} errors were logged making two republics");
            }
            finally
            {
                DropFactions(made);
            }
            return null;
        }

        // ---- g: Geological Landforms ----

        private sealed class Landform
        {
            public string id;
            public object node;
            public MethodInfo canHave;
            public bool trader, visitor;
        }

        /// <summary>Every landform with incident entries, and whether it keeps traders or visitors away (an entry for their worker at 0).</summary>
        private static List<Landform> Landforms()
        {
            var list = new List<Landform>();
            Type manager = AccessTools.TypeByName("GeologicalLandforms.GraphEditor.LandformManager");
            object byId = manager == null ? null : AccessTools.Property(manager, "LandformsById")?.GetValue(null);
            if (byId == null) return list;
            foreach (object lf in (IEnumerable)byId.GetType().GetProperty("Values").GetValue(byId))
            {
                object node = AccessTools.Property(lf.GetType(), "MapIncidents")?.GetValue(lf);
                if (node == null) continue;
                var l = new Landform { id = (string)AccessTools.Property(lf.GetType(), "Id")?.GetValue(lf) ?? lf.ToString(), node = node, canHave = AccessTools.Method(node.GetType(), "CanHaveIncidentNow", new[] { typeof(IncidentWorker) }) };
                if (AccessTools.Field(node.GetType(), "IncidentEntries")?.GetValue(node) is IEnumerable entries)
                    foreach (object e in entries)
                    {
                        var type = (Type)AccessTools.Field(e.GetType(), "WorkerType").GetValue(e);
                        float value = (float)AccessTools.Field(e.GetType(), "Value").GetValue(e);
                        if (type == typeof(IncidentWorker_TraderCaravanArrival) && value <= 0f) l.trader = true;
                        if (type == typeof(IncidentWorker_VisitorGroup) && value <= 0f) l.visitor = true;
                    }
                list.Add(l);
            }
            return list;
        }

        private static IncidentWorker Worker(Type t, IncidentDef def)
        {
            var w = (IncidentWorker)Activator.CreateInstance(t);
            w.def = def;
            return w;
        }

        /// <summary>g1: a landform that keeps traders or visitors out keeps our workers of them out too (they are asked as their vanilla twins).</summary>
        private static string G1()
        {
            List<Landform> all = Landforms();
            WChk("g1", all.Any(l => l.trader || l.visitor), $"no landform keeps traders or visitors out ({all.Count} landforms with incident entries)");
            IncidentWorker trader = Worker(typeof(IncidentWorker_TraderCaravanArrival_LW), IncidentDefOf.TraderCaravanArrival), visitor = Worker(typeof(IncidentWorker_VisitorGroup_LW), IncidentDefOf.VisitorGroup);
            WChk("g1", trader.GetType().Assembly == typeof(LandformsCompat).Assembly && visitor.GetType().Assembly == typeof(LandformsCompat).Assembly, "the case's workers are not Living World's");
            foreach (Landform l in all)
            {
                if (l.trader) WChk("g1", !(bool)l.canHave.Invoke(l.node, new object[] { trader }), $"{l.id} keeps traders out but our trader worker may fire there");
                if (l.visitor) WChk("g1", !(bool)l.canHave.Invoke(l.node, new object[] { visitor }), $"{l.id} keeps visitors out but our visitor worker may fire there");
            }
            return null;
        }

        /// <summary>g2 (control): our raid worker and vanilla's get the same answer on every landform.</summary>
        private static string G2()
        {
            IncidentWorker ours = Worker(typeof(IncidentWorker_RaidEnemy_LW), IncidentDefOf.RaidEnemy), vanilla = Worker(typeof(IncidentWorker_RaidEnemy), IncidentDefOf.RaidEnemy);
            foreach (Landform l in Landforms())
            {
                bool a = (bool)l.canHave.Invoke(l.node, new object[] { ours }), b = (bool)l.canHave.Invoke(l.node, new object[] { vanilla });
                WChk("g2", a == b, $"{l.id}: our raid worker reads {a}, vanilla's {b}");
            }
            return null;
        }

        /// <summary>A worker type of the test assembly that stands in for a subclass of ours.</summary>
        private sealed class TwinProbe : IncidentWorker_RaidEnemy_LW
        {
        }

        /// <summary>g3 (everywhere): every worker type of our assembly has a twin type that is not ours and that it can be used as.</summary>
        private static string G3()
        {
            Assembly ours = typeof(LandformsCompat).Assembly;
            int n = 0;
            foreach (Type t in ours.GetTypes().Where(t => typeof(IncidentWorker).IsAssignableFrom(t) && !t.IsAbstract))
            {
                Type twin = LandformsCompat.TwinType(t);
                n++;
                WChk("g3", twin != null && twin.Assembly != ours && twin.IsAssignableFrom(t) && typeof(IncidentWorker).IsAssignableFrom(twin), $"the twin of {t.Name} is {twin?.FullName ?? "null"}");
            }
            WChk("g3", n >= 3, $"only {n} incident worker types in the assembly");
            WChk("g3", LandformsCompat.TwinType(typeof(TwinProbe)) == typeof(IncidentWorker_RaidEnemy), $"the twin of a subclass of the raid worker is {LandformsCompat.TwinType(typeof(TwinProbe))?.Name}");
            WChk("g3", LandformsCompat.TwinType(typeof(IncidentWorker_RaidEnemy)) == typeof(IncidentWorker_RaidEnemy), "a vanilla type is not its own twin");
            IncidentWorker w = Worker(typeof(IncidentWorker_RaidEnemy), IncidentDefOf.RaidEnemy);
            WChk("g3", ReferenceEquals(LandformsCompat.VanillaTwin(w), w), "a vanilla worker was swapped for a twin");
            return null;
        }

        // ---- u: upstream filters ----

        private static string VehiclePathTaskCase()
        {
            const string worker = "   at Vehicles.World.WorldVehiclePathGrid.<RecalculateAllPathCostsAsync>b__38_0()";
            const string catcher = "   at CoreLib.Performance.TaskManager.<Run>g__ForgetAwaited|0_0(Task task)";
            const string text = "Exception thrown executing task.\nSystem.NullReferenceException: Object reference not set to an instance of an object.\n[Ref B450FB4A]\n"
                + worker + " in WorldVehiclePathGrid.cs:line 300\n" + worker + " in WorldVehiclePathGrid.cs:line 296\n"
                + "   at System.Threading.Tasks.Task.ExecuteWithThreadLocal()\n--- End of stack trace from previous location ---\n" + catcher;
            const string stack = "at LivingWorld.Testing.Patch_Log_Error_Count.Postfix(String text)\n   at Verse.Log.Error(String text)\n"
                + "   at SmashTools.ProjectSetup+RimWorldLogger+<>c__DisplayClass2_0.<CoreLib.Logger.ILogger.Error>b__0()\n   at CoreLib.Performance.UnityThread.Update()";
            WChk("u19", AutoTest.UpstreamReason(text, stack) == "Vehicle Framework path grid", "the Vehicle Framework path grid task was counted as ours");
            void Reject(string message, string trace, string what) =>
                WChk("u19", AutoTest.UpstreamReason(message, trace) == null, $"the path grid filter accepted {what}");
            Reject(text.Replace("NullReferenceException", "InvalidOperationException"), stack, "another exception");
            Reject(text.Replace("[Ref B450FB4A]", "   at OtherMod.Work()"), stack, "another throw site");
            Reject(text.Replace(catcher, ""), stack, "a missing task catcher");
            Reject(text.Replace("RecalculateAllPathCostsAsync", "OtherTask"), stack, "another vehicle task");
            Reject(text + "\n   at LivingWorld.Other.Run()", stack, "our frame in the task");
            Reject(text, stack + "\n   at LivingWorld.Other.Run()", "our caller in the logging stack");
            Reject(text, stack.Replace("RimWorldLogger", "OtherLogger"), "another logger on the Unity thread");
            Reject(text, "at Verse.Log.Error(String text)", "an unrelated logger");
            return null;
        }

        private static string RoamRaceCase()
        {
            const string text = "Job 1574232 faulted with exception: System.InvalidOperationException: Nullable object must have a value.\n[Ref A4E1DD7D]\n"
                + "   at Verse.HediffSet.get_RemoveRoamMtb()\n   at Verse.Pawn.get_RoamMtbDays()\n   at Verse.PathGridDoorsBlockedJob.Execute()\n   at Waylith.Jobs.WaylithJobRuntime.HandleState.ExecuteRun()";
            WChk("u20", AutoTest.UpstreamReason(text, null) != null, "the game's own roamer race was counted as ours");
            void Reject(string message, string what) => WChk("u20", AutoTest.UpstreamReason(message, null) == null, $"the roamer filter accepted {what}");
            Reject(text.Replace("get_RemoveRoamMtb", "get_BleedRateTotal"), "another value");
            Reject(text.Replace("Waylith.Jobs.WaylithJobRuntime.", "Verse.TickManager."), "the same fault outside a job");
            Reject(text + "\n   at LivingWorld.Other.Run()", "our frame in the job");
            return null;
        }

        private const string TicksAbsText = "Accessing TicksAbs but gameStartAbsTick is not set yet (we're most likely loading a map). This should never happen.";
        private const string TicksAbsStack = "at Verse.Log.Error(String text)\n at RimWorld.TaleRecorder.RecordTale\n at RimWorld.SpouseRelationUtility.DoDivorce(Pawn)\n at RimWorld.Scenario.PostIdeoChosen()\n at LivingWorld.Testing.AutoTest.StartGame()";
        private const string KcsgHead = "Error while resolving symbol \"kcsg_roomsgenfromstructure\" with params=rect=(33,38,110,99)\n\nException: System.NullReferenceException: Object reference not set to an instance of an object.\n";
        private const string KcsgSpawn = "   at Verse.GenSpawn.Spawn(Thing newThing, IntVec3 loc, Map map, Rot4 rot, WipeMode wipeMode, Boolean respawningAfterLoad, Boolean forbidLeavings)\n   at Verse.GenSpawn.Spawn(ThingDef def, IntVec3 loc, Map map, WipeMode wipeMode)\n   at KCSG.SymbolUtils.Generate(SymbolDef symbol, StructureLayoutDef layout, Map map, IntVec3 cell, Faction faction)\n   at KCSG.SymbolResolver_RoomGenFromStructure.Resolve(ResolveParams rp)\n";
        private const string KcsgText = KcsgHead + "   at Verse.Pawn.get_Dead()\n   at Verse.Pawn.SpawnSetup_Patch2(Pawn this, Map map, Boolean respawningAfterLoad)\n" + KcsgSpawn;
        private const string KcsgVehiclesText = KcsgHead + "   at Vehicles.Patch_Construction.RegisterThingSpawned(Thing newThing, IntVec3& loc, Map map, Rot4& rot, Thing& __result, Boolean respawningAfterLoad)\n   at Verse.GenSpawn.Spawn_Patch2(Thing newThing, IntVec3 loc, Map map, Rot4 rot, WipeMode wipeMode, Boolean respawningAfterLoad, Boolean forbidLeavings)\n   at Verse.GenSpawn.Spawn(ThingDef def, IntVec3 loc, Map map, WipeMode wipeMode)\n   at KCSG.SymbolUtils.Generate(SymbolDef symbol, StructureLayoutDef layout, Map map, IntVec3 cell, Faction faction)\n";
        private const string KcsgSettlementText = "Error while resolving symbol \"kcsg_settlement\" with params=rect=(49,38,108,97)\n\nException: System.NullReferenceException: Object reference not set to an instance of an object.\n   at Verse.Pawn.get_Dead()\n   at Verse.Pawn.SpawnSetup_Patch2(Pawn this, Map map, Boolean respawningAfterLoad)\n" + KcsgSpawn + "   at KCSG.SymbolResolver_Settlement.Resolve_Patch1(SymbolResolver_Settlement this, ResolveParams rp)\n    - PREFIX UrekD.LivingWorld: KCSG.SymbolResolver_Settlement.Resolve <- Void LivingWorld.Patch_KcsgSettlement_Resolve:Prefix(ResolveParams& rp)\n";
        private const string KcsgSpawnWrongSite = KcsgHead + "   at Verse.Thing.get_Position()\n   at Verse.Pawn.SpawnSetup_Patch2(Pawn this, Map map, Boolean respawningAfterLoad)\n" + KcsgSpawn;
        private const string KcsgOtherText = KcsgHead + "   at Verse.Thing.get_Position()\n   at KCSG.LayoutUtils.Generate(StructureLayoutDef layout, CellRect rect, Map map)\n   at KCSG.SymbolResolver_RoomGenFromStructure.Resolve(ResolveParams rp)\n";

        // The projectile edge fault as the news run logged it (frames of the stack that Log.Error was called from; the harness's tick driver is the only frames of ours).
        private const string EdgeTick = " at Verse.Thing.DoTick()\n at Verse.TickList.Tick()\n at Verse.TickManager.DoSingleTick()\n at LivingWorld.Testing.AutoTest.TickFrame()\n at LivingWorld.Testing.AutoTest.Update()\n at LivingWorld.Testing.Patch_Root_Update_AutoTest.Postfix()";
        private const string EdgeDeregisterText = "Bullet_MachinePistol1876 tried to de-register out of bounds at (100, 0, 95)";
        private const string EdgeRegionText = "Tried to get valid region out of bounds at (100, 0, 95)";
        private const string EdgeDeregisterStack = "at LivingWorld.Testing.Patch_Log_Error_Count.Postfix(String text)\n at Verse.Log.Error(String text)\n at Verse.ThingGrid.Deregister(Thing t, Boolean doEvenIfDespawned)\n at Verse.Thing.DeSpawn(DestroyMode mode)\n at Verse.Thing.Destroy(DestroyMode mode)\n at Verse.ThingGrid.Register(Thing t)\n at Verse.Thing.set_Position(IntVec3 value)\n at Verse.Projectile.TickInterval(Int32 delta)\n" + EdgeTick;
        private const string EdgeRegionStack = "at Verse.Log.Error(String text)\n at Verse.RegionGrid.GetValidRegionAt_NoRebuild(IntVec3 c)\n at Verse.Thing.DeSpawn(DestroyMode mode)\n at Verse.Thing.Destroy(DestroyMode mode)\n at Verse.ThingGrid.Register(Thing t)\n at Verse.Thing.set_Position(IntVec3 value)\n at Verse.Projectile.TickInterval(Int32 delta)\n" + EdgeTick;
        private const string EdgeNullText = "Exception ticking Bullet_MachinePistol1876: System.NullReferenceException: Object reference not set to an instance of an object.\n[Ref BBA27C21]\n   at Verse.Thing.set_Position(IntVec3 value)\n   at Verse.Projectile.TickInterval(Int32 delta)\n   at Verse.Thing.DoTick()\n   at Verse.TickList.Tick()\n";
        private const string EdgeNullStack = "at Verse.Log.Error(String text)\n at Verse.TickList.Tick()\n at Verse.TickManager.DoSingleTick()\n at LivingWorld.Testing.AutoTest.TickFrame()\n at LivingWorld.Testing.AutoTest.Update()";
        private const string EdgeReason = "vanilla projectile past the map edge";

        /// <summary>u1 to u8: the predicates that tell the two known upstream faults from ours, by the exact frames.</summary>
        private static string U(int n)
        {
            string r;
            switch (n)
            {
                case 1:
                    r = AutoTest.UpstreamReason(TicksAbsText, TicksAbsStack);
                    WChk("u1", r == "vanilla start-up spouse check", $"the TicksAbs error from the start-up spouse check reads '{r ?? "ours"}'");
                    break;
                case 2:
                    r = AutoTest.UpstreamReason(TicksAbsText, "at Verse.Log.Error(String text)\n at RimWorld.Scenario.PostIdeoChosen()\n at LivingWorld.Testing.AutoTest.StartGame()");
                    WChk("u2", r == null, $"a TicksAbs error without the divorce frame reads '{r}'");
                    r = AutoTest.UpstreamReason(TicksAbsText, "at Verse.Log.Error(String text)\n at LivingWorld.Systems.Something()");
                    WChk("u2", r == null, $"a TicksAbs error from elsewhere reads '{r}'");
                    r = AutoTest.UpstreamReason(TicksAbsText, TicksAbsStack.Replace("\n at RimWorld.TaleRecorder.RecordTale", "\n at LivingWorld.GameplayRegression.Prefix()\n at RimWorld.TaleRecorder.RecordTale"));
                    WChk("u2", r == null, $"a TicksAbs error with both vanilla frames and a gameplay frame of ours between them reads '{r}'");
                    r = AutoTest.UpstreamReason(TicksAbsText, "at LivingWorld.Testing.Patch_Log_Error_Count.Postfix(String text)\n " + TicksAbsStack + "\n at LivingWorld.Testing.AutoTest.Update()\n at LivingWorld.Testing.Patch_Root_Update_AutoTest.Postfix()");
                    WChk("u2", r == "vanilla start-up spouse check", $"the start-up stack with the counting postfix and the harness's update chain reads '{r ?? "ours"}'");
                    r = AutoTest.UpstreamReason(TicksAbsText, TicksAbsStack + "\n    - PREFIX UrekD.LivingWorld: Verse.PawnGenerator.GeneratePawn <- Void LivingWorld.Patch_PawnGenerator_TownFaith:Prefix(PawnGenerationRequest& request)");
                    WChk("u2", r == "vanilla start-up spouse check", $"the start-up stack with a patch list line of ours (a prefix that ran, not a frame) reads '{r ?? "ours"}'");
                    break;
                case 3:
                    r = AutoTest.UpstreamReason(KcsgText, "at x");
                    WChk("u3", r == "KCSG room generation", $"KCSG's room generation error reads '{r ?? "ours"}'");
                    r = AutoTest.UpstreamReason(KcsgVehiclesText, "at x");
                    WChk("u3", r == "KCSG room generation", $"the same error with another mod's frame on top (Vehicle Framework's prefix) reads '{r ?? "ours"}'");
                    r = AutoTest.UpstreamReason(KcsgSettlementText, "at x");
                    WChk("u3", r == "KCSG room generation", $"the same error through the settlement symbol, with only our own KCSG hook's patch line in it, reads '{r ?? "ours"}'");
                    break;
                case 4:
                    r = AutoTest.UpstreamReason(KcsgText + "   at LivingWorld.Testing.TownMapChecks.GenerateAndRemove(Settlement s)\n", "at x");
                    WChk("u4", r == null, $"the same error with a LivingWorld frame reads '{r}'");
                    r = AutoTest.UpstreamReason(KcsgText + "    - PREFIX UrekD.LivingWorld: x <- livingworld.patch\n", "at x");
                    WChk("u4", r == null, $"the same error with a patch line of ours reads '{r}'");
                    r = AutoTest.UpstreamReason(KcsgSettlementText + "    - PREFIX UrekD.LivingWorld: Verse.GenSpawn.Spawn <- Void LivingWorld.Patch_Other:Prefix()\n", "at x");
                    WChk("u4", r == null, $"the settlement symbol's error with a patch line of ours besides our KCSG hooks reads '{r}'");
                    r = AutoTest.UpstreamReason(KcsgSettlementText + "    - PREFIX UrekD.LivingWorld: Verse.GenSpawn.Spawn <- Void LivingWorld.Patch_KcsgSettlement_ResolveOther:Prefix()\n", "at x");
                    WChk("u4", r == null, $"the settlement symbol's error with a patch line of a longer-named patch than our KCSG hook reads '{r}'");
                    foreach (string hook in new[] { "Patch_KcsgSettlement_Resolve", "Patch_KcsgGenStep_ScatterAt" })
                    {
                        r = AutoTest.UpstreamReason(KcsgSettlementText + $"   at LivingWorld.{hook}.Prefix(ResolveParams& rp)\n", "at x");
                        WChk("u4", r == null, $"the settlement symbol's error with a runtime frame of our hook {hook} reads '{r}'");
                    }
                    break;
                case 5:
                    r = AutoTest.UpstreamReason(KcsgOtherText, "at x");
                    WChk("u5", r == null, $"a null reference in the room generation that is not under the spawn of a def reads '{r}'");
                    r = AutoTest.UpstreamReason(KcsgSpawnWrongSite, "at x");
                    WChk("u5", r == null, $"a null reference with the spawn of a def below it but another top frame (Thing.get_Position) reads '{r}'");
                    break;
                case 7:
                    r = AutoTest.UpstreamReason(EdgeDeregisterText, EdgeDeregisterStack);
                    WChk("u7", r == EdgeReason, $"the projectile's de-register error reads '{r ?? "ours"}'");
                    r = AutoTest.UpstreamReason(EdgeRegionText, EdgeRegionStack);
                    WChk("u7", r == EdgeReason, $"the projectile's region error reads '{r ?? "ours"}'");
                    r = AutoTest.UpstreamReason(EdgeNullText, EdgeNullStack);
                    WChk("u7", r == EdgeReason, $"the projectile's null reference reads '{r ?? "ours"}'");
                    r = AutoTest.UpstreamReason(EdgeDeregisterText, EdgeDeregisterStack + "\n    - PREFIX UrekD.LivingWorld: Verse.Thing.Destroy <- Void LivingWorld.Patch_Other:Prefix()");
                    WChk("u7", r == EdgeReason, $"the de-register error with a patch list line of ours (a prefix that ran, not a frame) reads '{r ?? "ours"}'");
                    break;
                case 8:
                    r = AutoTest.UpstreamReason(EdgeDeregisterText, EdgeDeregisterStack.Replace(" at Verse.Thing.DeSpawn(", " at LivingWorld.Settlements.Something.Run()\n at Verse.Thing.DeSpawn("));
                    WChk("u8", r == null, $"the de-register error with a gameplay frame of ours under it reads '{r}'");
                    r = AutoTest.UpstreamReason(EdgeDeregisterText, EdgeDeregisterStack.Replace(" at Verse.Projectile.TickInterval(Int32 delta)", " at Verse.Pawn.Tick()"));
                    WChk("u8", r == null, $"the de-register error under something other than a projectile's tick reads '{r}'");
                    r = AutoTest.UpstreamReason(EdgeRegionText, EdgeRegionStack.Replace(" at Verse.Thing.set_Position(IntVec3 value)\n at Verse.Projectile.TickInterval(Int32 delta)\n", " at Verse.Projectile.TickInterval(Int32 delta)\n at Verse.Thing.set_Position(IntVec3 value)\n"));
                    WChk("u8", r == null, $"the region error with the projectile's tick above the position change (not below it) reads '{r}'");
                    r = AutoTest.UpstreamReason(EdgeRegionText, "at Verse.Log.Error(String text)\n at Verse.RegionGrid.GetValidRegionAt_NoRebuild(IntVec3 c)\n at LivingWorld.Testing.AutoTest.TickFrame()");
                    WChk("u8", r == null, $"a region error with no projectile in the stack reads '{r}'");
                    r = AutoTest.UpstreamReason(EdgeNullText.Replace("at Verse.Thing.set_Position(IntVec3 value)", "at Verse.Pawn.get_Dead()"), EdgeNullStack);
                    WChk("u8", r == null, $"a null reference with another top frame reads '{r}'");
                    r = AutoTest.UpstreamReason(EdgeNullText + "   at LivingWorld.Systems.Something.Run()\n", EdgeNullStack);
                    WChk("u8", r == null, $"the null reference with a frame of ours in its text reads '{r}'");
                    r = AutoTest.UpstreamReason(EdgeNullText, EdgeNullStack.Replace(" at Verse.TickList.Tick()", " at LivingWorld.Systems.Something.Run()\n at Verse.TickList.Tick()"));
                    WChk("u8", r == null, $"the null reference logged under a gameplay frame of ours reads '{r}'");
                    r = AutoTest.UpstreamReason(EdgeDeregisterText + " and more", EdgeDeregisterStack);
                    WChk("u8", r == null, $"a de-register text with more than the vanilla line reads '{r}'");
                    break;
                default:
                    r = AutoTest.UpstreamReason("Exception: System.NullReferenceException: Object reference not set to an instance of an object.\n   at Verse.Pawn.get_Dead()", TicksAbsStack);
                    WChk("u6", r == null, $"a plain null reference reads '{r}'");
                    r = AutoTest.UpstreamReason("Could not get new name (first rule pack: x)", TicksAbsStack);
                    WChk("u6", r == null, $"an unrelated error reads '{r}'");
                    break;
            }
            return null;
        }

        // ---- k6f: the verdict of k6 on controlled stats ----

        /// <summary>
        /// k6f: k6's verdict (TownMapChecks.K6Judge) on made-up stats, so the layouts a world happens to give do not decide which boundary is tried: no food with other goods whose
        /// aggregate value is unchanged is the named skip and no problem; food that thinned passes; a food stack that rounding kept whole is valid; food that stayed though the rounding
        /// forbids it fails.
        /// </summary>
        private static string K6F()
        {
            CommodityDef food = LWDefOf.LW_Food, other = Commodities.All.FirstOrDefault(c => c != food);
            WChk("k6f", food != null && other != null, "the food commodity or another one is missing");
            if (food == null || other == null) return null;
            TownMapStats Stats(float totalBefore, float totalAfter)
            {
                var s = new TownMapStats { stockpileValueBefore = totalBefore, stockpileValueAfter = totalAfter };
                s.byCommodity[other] = (5, 100f, 5, 100f);
                s.afterBounds[other] = (100f, 100f);
                return s;
            }
            var bad = new List<string>();
            TownMapStats st = Stats(100f, 100f);
            string r = TownMapChecks.K6Judge(bad, st, food, 0.1f);
            WChk("k6f", r == "no food in the stockpiles of this layout", $"a layout with no food but other goods reads '{r ?? "judged"}', expected the named skip");
            WChk("k6f", bad.Count == 0, $"a layout with no food but other goods of an unchanged value gave problems: {string.Join(" | ", bad)}");

            bad.Clear();
            st = Stats(200f, 140f);
            st.byCommodity[food] = (10, 100f, 4, 40f);
            st.afterBounds[food] = (30f, 50f);
            r = TownMapChecks.K6Judge(bad, st, food, 0.4f);
            WChk("k6f", r == null && bad.Count == 0, $"food thinned within its bounds reads '{r}' with problems: {string.Join(" | ", bad)}");

            bad.Clear();
            st = Stats(110f, 110f);
            st.byCommodity[food] = (1, 10f, 1, 10f);
            st.afterBounds[food] = (0f, 10f);
            r = TownMapChecks.K6Judge(bad, st, food, 0.5f);
            WChk("k6f", r == null && bad.Count == 0, $"a single food unit that the random rounding kept reads '{r}' with problems: {string.Join(" | ", bad)}");

            bad.Clear();
            st = Stats(200f, 200f);
            st.byCommodity[food] = (10, 100f, 10, 100f);
            st.afterBounds[food] = (30f, 50f);
            r = TownMapChecks.K6Judge(bad, st, food, 0.4f);
            WChk("k6f", bad.Count > 0, "food left whole though the rounding bounds 30..50 forbid it passed");
            return null;
        }

        // ---- v: Vehicle Framework ----

        private static string NoVehicleApi;

        private sealed class VehicleApi
        {
            public Type defType, spawner, pawnType, helper;
            public MethodInfo generate, tryAdd, make;
            public FieldInfo type;
            public PropertyInfo aboard;
        }

        private static VehicleApi Api()
        {
            var a = new VehicleApi
            {
                defType = AccessTools.TypeByName("Vehicles.VehicleDef"), spawner = AccessTools.TypeByName("Vehicles.VehicleSpawner"),
                pawnType = AccessTools.TypeByName("Vehicles.VehiclePawn"), helper = AccessTools.TypeByName("Vehicles.CaravanHelper"),
            };
            a.generate = a.spawner == null || a.defType == null ? null : AccessTools.Method(a.spawner, "GenerateVehicle", new[] { a.defType, typeof(Faction) });
            a.tryAdd = a.pawnType == null ? null : AccessTools.Method(a.pawnType, "TryAddPawn", new[] { typeof(Pawn) });
            a.make = a.helper == null ? null : AccessTools.Method(a.helper, "MakeVehicleCaravan", new[] { typeof(IEnumerable<Pawn>), typeof(Faction), typeof(PlanetTile), typeof(bool) });
            a.type = a.defType == null ? null : AccessTools.Field(a.defType, "type");
            a.aboard = a.pawnType == null ? null : AccessTools.Property(a.pawnType, "AllPawnsAboard");
            var lost = new List<string>();
            if (a.defType == null) lost.Add("Vehicles.VehicleDef");
            if (a.spawner == null || a.generate == null) lost.Add("VehicleSpawner.GenerateVehicle(VehicleDef, Faction)");
            if (a.pawnType == null || a.tryAdd == null) lost.Add("VehiclePawn.TryAddPawn(Pawn)");
            if (a.aboard == null) lost.Add("VehiclePawn.AllPawnsAboard");
            if (a.helper == null || a.make == null) lost.Add("CaravanHelper.MakeVehicleCaravan(IEnumerable<Pawn>, Faction, PlanetTile, bool)");
            if (a.type == null) lost.Add("VehicleDef.type");
            NoVehicleApi = lost.Count == 0 ? null : string.Join(", ", lost);
            return lost.Count == 0 ? a : null;
        }

        private sealed class VehicleFix : IDisposable
        {
            public Caravan caravan;
            public Pawn vehicle, colonist;
            public bool aboard;

            /// <summary>
            /// The vehicle goes first, while it is in the caravan (a vehicle that is neither spawned nor in a caravan logs an error when destroyed: its passengers step out into the
            /// caravan instead), then the caravan and everyone who was in it.
            /// </summary>
            public void Dispose()
            {
                if (caravan != null && !caravan.Destroyed)
                {
                    if (vehicle != null && !vehicle.Destroyed) vehicle.Destroy();
                    var pawns = new List<Pawn>(caravan.PawnsListForReading);
                    caravan.RemoveAllPawns();
                    caravan.Destroy();
                    Discard(pawns.Concat(new[] { vehicle, colonist }).Distinct().ToArray());
                }
                else Discard(vehicle, colonist);
            }
        }

        /// <summary>Tiles beside the colony a caravan can stand on (free, passable, where an encounter map could be made, on the road surface), nearest first.</summary>
        private static List<PlanetTile> TilesBesideHome(int count)
        {
            var found = new List<PlanetTile>();
            Map home = Find.AnyPlayerHomeMap;
            if (home == null) return found;
            PlanetLayer layer = home.Tile.Layer;
            var ring = new List<PlanetTile> { home.Tile };
            var seen = new HashSet<int> { home.Tile.tileId };
            var next = new List<PlanetTile>();
            var buf = new List<PlanetTile>();
            for (int depth = 0; depth < 4 && found.Count < count; depth++)
            {
                next.Clear();
                foreach (PlanetTile t in ring)
                {
                    layer.GetTileNeighbors(t, buf);
                    foreach (PlanetTile n0 in buf)
                    {
                        var n = new PlanetTile(n0.tileId, layer);
                        if (!seen.Add(n.tileId)) continue;
                        next.Add(n);
                        if (!Find.World.Impassable(n) && !Find.WorldObjects.AnyWorldObjectAt(n) && CaravanIncidentUtility.CanFireIncidentWhichWantsToGenerateMapAt(n) && Roads.SurfaceId(Roads.Surface(), n) >= 0) found.Add(n);
                    }
                }
                ring = new List<PlanetTile>(next);
            }
            return found;
        }

        /// <summary>
        /// A fresh colonist who can negotiate and fight: a random backstory can disable Social (then no caravan with this pawn has a negotiator, <c>Pawn.CanTradeWith</c>: v5)
        /// or Violent (then <c>Sieges.CannotRelieve</c> finds no fighter: v4), and either reads as a broken command. Null when none came out of 40 tries.
        /// </summary>
        private static Pawn CapableColonist()
        {
            for (int i = 0; i < 40; i++)
            {
                Pawn p = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer, forceGenerateNewPawn: true));
                if (p.skills != null && !p.skills.GetSkill(SkillDefOf.Social).TotallyDisabled && !p.WorkTagIsDisabled(WorkTags.Violent)) return p;
                p.Discard(silentlyRemoveReferences: true);
            }
            return null;
        }

        /// <summary>A vehicle (a land one that takes a passenger) with a fresh colonist aboard or beside it, as a caravan; null with <paramref name="why"/> when the world gives none.</summary>
        private static VehicleFix MakeVehicleCaravan(PlanetTile tile, bool board, out string why)
        {
            why = null;
            VehicleApi api = Api();
            if (api == null)
            {
                why = "Vehicle Framework is active but these members were not found: " + NoVehicleApi;
                wcProblems.Add("compat (vehicles): " + why);
                return null;
            }
            var lands = DefDatabase<ThingDef>.AllDefsListForReading.Where(d => api.defType.IsInstanceOfType(d) && api.type.GetValue(d)?.ToString() == "Land").ToList();
            if (lands.Count == 0)
            {
                why = "no land vehicle def";
                return null;
            }
            foreach (ThingDef def in lands.Take(6))
            {
                Pawn vehicle = null, colonist = null;
                try
                {
                    vehicle = (Pawn)api.generate.Invoke(null, new object[] { def, Faction.OfPlayer });
                    colonist = CapableColonist();
                    if (colonist == null)
                    {
                        vehicle.Discard(silentlyRemoveReferences: true);
                        why = "no colonist who can negotiate and fight was generated";
                        return null;
                    }
                    if (board && !((bool)api.tryAdd.Invoke(vehicle, new object[] { colonist }) && ((IEnumerable<Pawn>)api.aboard.GetValue(vehicle)).Contains(colonist)))
                    {
                        // Never spawned: nothing to destroy (a destroyed unspawned vehicle logs an error), the pawns are only dropped.
                        vehicle.Discard(silentlyRemoveReferences: true);
                        colonist.Discard(silentlyRemoveReferences: true);
                        continue;
                    }
                    var members = new List<Pawn> { vehicle };
                    if (!board) members.Add(colonist);
                    var caravan = (Caravan)api.make.Invoke(null, new object[] { members, Faction.OfPlayer, tile, true });
                    return new VehicleFix { caravan = caravan, vehicle = vehicle, colonist = colonist, aboard = board };
                }
                catch (Exception)
                {
                    vehicle?.Discard(silentlyRemoveReferences: true);
                    colonist?.Discard(silentlyRemoveReferences: true);
                    throw;
                }
            }
            why = "no land vehicle takes a passenger";
            return null;
        }

        private static void Discard(params Pawn[] pawns)
        {
            foreach (Pawn p in pawns)
            {
                if (p == null) continue;
                if (!p.Destroyed) p.Destroy();
                if (!p.Discarded) p.Discard(silentlyRemoveReferences: true);
            }
        }

        private static List<Gizmo> BuildGizmos(Caravan c)
        {
            Find.WorldSelector.ClearSelection();
            Find.WorldSelector.Select(c, playSound: false);
            try
            {
                return c.GetComponent<CompRoadBuilder>()?.GetGizmos().ToList() ?? new List<Gizmo>();
            }
            finally
            {
                Find.WorldSelector.ClearSelection();
            }
        }

        private static string Fixture(PlanetTile? tile, out PlanetTile at, int index = 0)
        {
            List<PlanetTile> tiles = TilesBesideHome(index + 1);
            at = tiles.Count > index ? tiles[index] : PlanetTile.Invalid;
            return tiles.Count > index ? null : "no free tile beside the colony";
        }

        /// <summary>v1: the vehicle caravan is offered the build command, disabled with the vehicle reason; a plain caravan's command is there and is not.</summary>
        private static string V1()
        {
            string tileWhy = Fixture(null, out PlanetTile at);
            if (tileWhy != null) return tileWhy;
            using (VehicleFix v = MakeVehicleCaravan(at, board: true, out string why))
            {
                if (v == null) return why;
                string reason = "LW_Roads_Vehicle".Translate().Resolve();
                WChk("v1", v.caravan.GetComponent<CompRoadBuilder>() != null, "the vehicle caravan has no road builder comp");
                List<Gizmo> gizmos = BuildGizmos(v.caravan);
                WChk("v1", gizmos.Count == 1 && gizmos[0].Disabled && gizmos[0].disabledReason == reason, $"the vehicle caravan has {gizmos.Count} commands" + (gizmos.Count == 1 ? $", disabled {gizmos[0].Disabled} with '{gizmos[0].disabledReason}', expected '{reason}'" : ""));
                if (gizmos.Count == 1) WChk("v1", gizmos[0] is Command c && c.Label == "LW_Roads_Build".Translate().Resolve(), "the vehicle's command is not the build command");
            }
            Pawn colonist = RoadChecks.TempColonist();
            if (colonist == null) return "no temporary colonist for the plain caravan";
            Caravan plain = RoadChecks.MakeCaravan(at, colonist);
            try
            {
                List<Gizmo> gizmos = BuildGizmos(plain);
                WChk("v1", gizmos.Count == 1 && !(gizmos[0].Disabled && gizmos[0].disabledReason == "LW_Roads_Vehicle".Translate().Resolve()), $"a plain caravan has {gizmos.Count} commands" + (gizmos.Count == 1 ? $", disabled with '{gizmos[0].disabledReason}'" : ""));
            }
            finally
            {
                RoadChecks.DisposeCaravan(plain);
            }
            return null;
        }

        private static int MessagesLike(string text) =>
            Traverse.Create(typeof(Messages)).Field<List<Message>>("liveMessages").Value.Count(m => m.text == text);

        /// <summary>v2: the click on a target is refused with the message, once, and the targeting ends (true) with no job.</summary>
        private static string V2()
        {
            string tileWhy = Fixture(null, out PlanetTile at);
            if (tileWhy != null) return tileWhy;
            using (VehicleFix v = MakeVehicleCaravan(at, board: true, out string why))
            {
                if (v == null) return why;
                CompRoadBuilder comp = v.caravan.GetComponent<CompRoadBuilder>();
                if (comp == null)
                {
                    WChk("v2", false, "the vehicle caravan has no road builder comp");
                    return null;
                }
                PlanetTile target = at;
                var buf = new List<PlanetTile>();
                for (int i = 0; i < 3; i++)
                {
                    at.Layer.GetTileNeighbors(target, buf);
                    target = new PlanetTile(buf.First(n => n.tileId != at.tileId && Find.WorldGrid.ApproxDistanceInTiles(at, n) > Find.WorldGrid.ApproxDistanceInTiles(at, target)).tileId, at.Layer);
                }
                string text = "LW_Roads_Vehicle".Translate().Resolve();
                int before = MessagesLike(text);
                bool done = comp.OnTargetChosen(LWRoadDefOf.DirtRoad, at, new GlobalTargetInfo(target));
                WChk("v2", done, "the click returned false: the targeting would go on for a click that cannot be corrected");
                WChk("v2", !comp.HasJob, "the vehicle caravan has a road job after the click");
                WChk("v2", MessagesLike(text) == before + 1, $"the refusal was said {MessagesLike(text) - before} times, expected once");
            }
            return null;
        }

        /// <summary>A hostile faction with a war band kind at hand (the pirates, or any enemy of the colony), and one of its towns.</summary>
        private static Faction Hostile(out Settlement origin)
        {
            origin = null;
            foreach (Faction f in Find.FactionManager.AllFactionsListForReading)
            {
                if (f.IsPlayer || f.defeated || f.Hidden || !f.HostileTo(Faction.OfPlayer) || f.def.pawnGroupMakers.NullOrEmpty()) continue;
                Settlement s = Find.WorldObjects.Settlements.FirstOrDefault(x => x.Faction == f);
                if (s == null) continue;
                origin = s;
                return f;
            }
            return null;
        }

        private static string V3()
        {
            foreach (bool aboard in new[] { true, false })
            {
                string tileWhy = Fixture(null, out PlanetTile at);
                if (tileWhy != null) return tileWhy;
                Faction enemy = Hostile(out Settlement origin);
                if (enemy == null) return "no hostile faction with a town";
                using (VehicleFix v = MakeVehicleCaravan(at, aboard, out string why))
                {
                    if (v == null) return why;
                    bool noMap = Interception.TestNoMap;
                    WorldParty band = null;
                    int errors = AutoTest.ErrorCount, encounters = Interception.StatEncounters;
                    try
                    {
                        Interception.TestNoMap = true;
                        band = WorldParty.Launch(LWPartyDefOf.LW_WarBand, enemy, origin, null, at);
                        band.Tile = at; // Launch puts a party at its origin's tile
                        band.strength = 120f;
                        bool met = Interception.TryEncounter(band);
                        string who = aboard ? "colonist aboard" : "colonist beside the vehicle";
                        WChk("v3", met, $"({who}) the war band on the vehicle caravan's tile did not meet it");
                        WChk("v3", band.Destroyed, $"({who}) the band is still in the world after the encounter");
                        WChk("v3", Interception.StatEncounters == encounters + 1, $"({who}) encounters rose by {Interception.StatEncounters - encounters}, expected 1");
                        WChk("v3", AutoTest.ErrorCount == errors, $"({who}) {AutoTest.ErrorCount - errors} errors were logged");
                    }
                    finally
                    {
                        Interception.TestNoMap = noMap;
                        if (band != null && !band.Destroyed) band.Destroy();
                    }
                }
            }
            return null;
        }

        /// <summary>v4: a camp besieging a town next to the vehicle caravan: the relief command is there, and the attack starts without an error.</summary>
        private static string V4()
        {
            if (!Sieges.Active) return "sieges are off";
            string tileWhy = Fixture(null, out PlanetTile at);
            if (tileWhy != null) return tileWhy;
            Faction enemy = Hostile(out Settlement origin);
            if (enemy == null) return "no hostile faction with a town";
            Settlement town = Find.WorldObjects.Settlements.FirstOrDefault(s => s.Faction != null && s.Faction != enemy && !s.Faction.IsPlayer);
            if (town == null) return "no town to besiege";
            using (VehicleFix v = MakeVehicleCaravan(at, board: true, out string why))
            {
                if (v == null) return why;
                bool noMap = Interception.TestNoMap;
                WorldParty camp = null;
                int errors = AutoTest.ErrorCount;
                try
                {
                    Interception.TestNoMap = true;
                    camp = WorldParty.Launch(LWPartyDefOf.LW_WarBand, enemy, origin, town, at);
                    camp.Tile = at;
                    camp.strength = 100f;
                    camp.siegeUntilTick = Find.TickManager.TicksGame + GenDate.TicksPerDay;
                    camp.siegeFactionId = enemy.loadID;
                    camp.siegeEngagedTick = -1;
                    // The command needs a camp next to a spawned town of its target: the caravan is on the camp's own tile.
                    List<Gizmo> gizmos = Sieges.ReliefGizmos(v.caravan).ToList();
                    WChk("v4", gizmos.Count == 1, $"the vehicle caravan on a camp is offered {gizmos.Count} relief commands, expected 1");
                    bool started = Sieges.StartRelief(v.caravan, camp);
                    WChk("v4", started, $"the attack on the camp did not start ('{Sieges.CannotRelieve(v.caravan, camp)}'; colonist violent-disabled {v.colonist.WorkTagIsDisabled(WorkTags.Violent)})");
                    WChk("v4", AutoTest.ErrorCount == errors, $"{AutoTest.ErrorCount - errors} errors were logged");
                }
                finally
                {
                    Interception.TestNoMap = noMap;
                    if (camp != null && !camp.Destroyed) camp.Destroy();
                }
            }
            return null;
        }

        private static string DIAG(VehicleFix v, Faction friend, WorldParty m)
        {
            var sb = new System.Text.StringBuilder(" [diag:");
            foreach (Pawn p in v.caravan.PawnsListForReading)
                sb.Append($" {p.LabelShort}({p.def.defName}) dead={p.Dead} downed={p.Downed} mental={p.InMentalState} owner={v.caravan.IsOwner(p)} skills={p.skills != null} socialDisabled={p.skills?.GetSkill(SkillDefOf.Social).TotallyDisabled} statDisabled={StatDefOf.TradePriceImprovement.Worker.IsDisabledFor(p)} canTrade='{p.CanTradeWith(friend, m.TraderKind).Reason}' accepted={p.CanTradeWith(friend, m.TraderKind).Accepted};");
            sb.Append($" colonist={v.colonist.LabelShort} faction={v.colonist.Faction} kind={m.TraderKind?.defName} permit={m.TraderKind?.permitRequiredForTrading?.defName}]");
            return sb.ToString();
        }

        /// <summary>v5: merchants on the caravan's tile: the trade command is enabled, the best negotiator is the colonist aboard, and a trade session opens and closes with goods to buy.</summary>
        private static string V5()
        {
            foreach (bool aboard in new[] { true, false })
            {
                string tileWhy = Fixture(null, out PlanetTile at);
                if (tileWhy != null) return tileWhy;
                Faction friend = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(f => !f.IsPlayer && !f.defeated && !f.Hidden && !f.HostileTo(Faction.OfPlayer) && !f.def.caravanTraderKinds.NullOrEmpty()
                    && Find.WorldObjects.Settlements.Any(s => s.Faction == f));
                if (friend == null) return "no friendly faction with traders";
                Settlement origin = Find.WorldObjects.Settlements.First(s => s.Faction == friend);
                using (VehicleFix v = MakeVehicleCaravan(at, aboard, out string why))
                {
                    if (v == null) return why;
                    WorldParty merchants = null;
                    int errors = AutoTest.ErrorCount;
                    string who = aboard ? "colonist aboard" : "colonist beside the vehicle";
                    try
                    {
                        merchants = WorldParty.Launch(LWPartyDefOf.LW_Merchants, friend, origin, null, at);
                        merchants.Tile = at;
                        List<Gizmo> gizmos = merchants.GetCaravanGizmos(v.caravan).ToList();
                        var trade = gizmos.OfType<Command>().FirstOrDefault(c => c.Label == "LW_TradeWithParty".Translate(merchants.Label).Resolve());
                        WChk("v5", trade != null && !trade.Disabled, $"({who}) the trade command is {(trade == null ? "missing" : "disabled with '" + trade.disabledReason + "'")}");
                        Pawn negotiator = BestCaravanPawnUtility.FindBestNegotiator(v.caravan, friend, merchants.TraderKind);
                        WChk("v5", negotiator == v.colonist, $"({who}) the best negotiator is {negotiator?.LabelShort ?? "nobody"}, expected the colonist" + DIAG(v, friend, merchants));
                        if (negotiator != null)
                        {
                            TradeSession.SetupWith(merchants, negotiator, giftMode: false);
                            try
                            {
                                WChk("v5", TradeSession.deal != null && TradeSession.deal.AllTradeables.Count > 0, $"({who}) the trade session has no tradeables");
                            }
                            finally
                            {
                                TradeSession.Close();
                            }
                        }
                        WChk("v5", AutoTest.ErrorCount == errors, $"({who}) {AutoTest.ErrorCount - errors} errors were logged");
                    }
                    finally
                    {
                        if (merchants != null && !merchants.Destroyed) merchants.Destroy();
                    }
                }
            }
            return null;
        }

        /// <summary>v6: made before the save (<see cref="WaveBeforeSave"/>) and read after the reload (<see cref="WaveAfterReload"/>): it exists, has the road comp, no job, and its colonist is aboard.</summary>
        private static string V6()
        {
            if (!v6Made) return v6Note ?? "the vehicle caravan was not made before the save";
            WChk("v6", v6Checked, v6Note ?? "the vehicle caravan was not looked at after the reload");
            return null;
        }

        private static VehicleFix v6Fix;

        private static void WaveBeforeSave()
        {
            if (!VehiclesCompat.Expected) return;
            try
            {
                v6Note = Fixture(null, out PlanetTile at, index: 1);
                if (v6Note != null) return;
                v6Fix = MakeVehicleCaravan(at, board: true, out string why);
                if (v6Fix == null)
                {
                    v6Note = why;
                    return;
                }
                v6Made = true;
                v6CaravanId = v6Fix.caravan.ID;
                v6ColonistId = v6Fix.colonist.ThingID;
            }
            catch (Exception e)
            {
                wcProblems.Add($"compat (v6): {e.GetType().Name}: {e.Message} (before the save)");
            }
        }

        private static void WaveAfterReload()
        {
            if (!v6Made) return;
            try
            {
                Caravan c = Find.WorldObjects.Caravans.FirstOrDefault(x => x.ID == v6CaravanId);
                if (c == null)
                {
                    wcProblems.Add("compat (v6): the vehicle caravan is gone after the reload");
                    return;
                }
                CompRoadBuilder comp = c.GetComponent<CompRoadBuilder>();
                WChk("v6", comp != null && !comp.HasJob, comp == null ? "the reloaded vehicle caravan has no road builder comp" : "the reloaded vehicle caravan has a road job");
                VehicleApi api = Api();
                Pawn vehicle = c.PawnsListForReading.FirstOrDefault(p => api != null && api.pawnType.IsInstanceOfType(p));
                bool aboard = vehicle != null && ((IEnumerable<Pawn>)api.aboard.GetValue(vehicle)).Any(p => p.ThingID == v6ColonistId);
                WChk("v6", aboard, "the colonist is not aboard the vehicle after the reload");
                v6Checked = true;
                // The fixture is taken down here: it is not part of the world the remaining checks read.
                var fix = new VehicleFix { caravan = c, vehicle = vehicle, colonist = c.PawnsListForReading.Concat(vehicle == null ? new Pawn[0] : (IEnumerable<Pawn>)api.aboard.GetValue(vehicle)).FirstOrDefault(p => p.ThingID == v6ColonistId) };
                fix.Dispose();
            }
            catch (Exception e)
            {
                wcProblems.Add($"compat (v6): {e.GetType().Name}: {e.Message} (after the reload)");
            }
        }

        // ---- h: Humanoid Alien Races ----

        private static HashSet<T> HarSet<T>(string field)
        {
            Type settings = AccessTools.TypeByName("AlienRace.RaceRestrictionSettings");
            return (HashSet<T>)AccessTools.Field(settings, field).GetValue(null);
        }

        /// <summary>h1: a raider's upgraded weapon is never one its race may not carry: with all the better ones restricted but one, that one comes every time; with all restricted, none is taken.</summary>
        private static string H1()
        {
            HashSet<ThingDef> restricted = HarSet<ThingDef>("weaponRestricted");
            MethodInfo candidates = AccessTools.Method(typeof(RaidGear), "Candidates");
            ThingDef old = DefDatabase<ThingDef>.GetNamed("Bow_Short");
            float cap = Mathf.Max(200f, old.BaseMarketValue * 5f);
            var pool = new List<ThingDef>();
            foreach (TechLevel t in new[] { TechLevel.Industrial, TechLevel.Medieval })
                pool.AddRange(((List<ThingDef>)candidates.Invoke(null, new object[] { t, true })).Where(d => d.BaseMarketValue <= cap));
            // One a human may carry to begin with: a race's own whitelist can already bar the cheapest, and then "all but keep restricted" could never give it.
            List<ThingDef> industrial = ((List<ThingDef>)candidates.Invoke(null, new object[] { TechLevel.Industrial, true })).Where(d => d.BaseMarketValue <= cap && HarCompat.CanEquip(d, ThingDefOf.Human)).ToList();
            if (industrial.Count == 0) return "no Industrial ranged candidate within the cap";
            ThingDef keep = industrial.OrderBy(d => d.BaseMarketValue).ThenBy(d => d.defName).First();
            Faction faction = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(f => !f.IsPlayer && f.def.humanlikeFaction && f.HostileTo(Faction.OfPlayer)) ?? Find.FactionManager.RandomEnemyFaction();
            var added = new List<ThingDef>();
            Pawn p = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Drifter, faction, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true));
            try
            {
                void Arm()
                {
                    p.equipment.DestroyAllEquipment();
                    p.equipment.AddEquipment((ThingWithComps)ThingMaker.MakeThing(old));
                }
                void Restrict(Func<ThingDef, bool> which)
                {
                    foreach (ThingDef d in pool.Where(which))
                        if (restricted.Add(d)) added.Add(d);
                }
                // The control: nothing of the pool restricted.
                Rand.PushState(0x48415231);
                try
                {
                    Arm();
                    WChk("h1", RaidGear.Upgrade(p, TechLevel.Industrial), "with nothing restricted the raider's weapon was not upgraded");
                    // All the pool but one restricted: the one, ten times.
                    Restrict(d => d != keep);
                    for (int i = 0; i < 10; i++)
                    {
                        Arm();
                        bool upgraded = RaidGear.Upgrade(p, TechLevel.Industrial);
                        WChk("h1", upgraded && p.equipment.Primary?.def == keep, $"upgrade {i + 1}: {(upgraded ? p.equipment.Primary?.def.defName : "not upgraded")}, expected only {keep.defName} to be allowed");
                    }
                    // All of the pool restricted: none is taken, the old weapon stays.
                    Restrict(d => true);
                    Arm();
                    bool any = RaidGear.Upgrade(p, TechLevel.Industrial);
                    WChk("h1", !any && p.equipment.Primary?.def == old, $"with every candidate restricted the upgrade gave {p.equipment.Primary?.def.defName} (upgraded {any}), expected the old {old.defName} kept");
                }
                finally
                {
                    Rand.PopState();
                }
            }
            finally
            {
                foreach (ThingDef d in added) restricted.Remove(d);
                Discard(p);
            }
            return null;
        }

        /// <summary>h2: a town's mix lists a people the global restriction bars: the generation keeps the baseliner and not that people.</summary>
        private static string H2()
        {
            if (!ModsConfig.BiotechActive) return "Biotech is not active";
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            XenotypeDef barred = DefDatabase<XenotypeDef>.AllDefsListForReading.FirstOrDefault(x => x != XenotypeDefOf.Baseliner && x.canGenerateAsCombatant);
            if (barred == null) return "no combatant xenotype other than the baseliner";
            CompSettlementLife town = null;
            PawnKindDef kind = null;
            foreach (CompSettlementLife s in comp.activeSettlements)
            {
                Faction owner = s.Settlement.Faction;
                if (!s.Active || owner == null || owner.IsPlayer || owner.def.pawnGroupMakers == null) continue;
                kind = owner.def.pawnGroupMakers.Where(m => m.kindDef == PawnGroupKindDefOf.Combat && m.options != null).SelectMany(m => m.options).Select(o => o.kind)
                    .FirstOrDefault(k => k != null && k.race == ThingDefOf.Human && k.useFactionXenotypes && k.xenotypeSet == null);
                if (kind == null) continue;
                town = s;
                break;
            }
            if (town == null) return "no town of a faction with a human combat kind that takes the faction's xenotypes";
            HashSet<XenotypeDef> restricted = HarSet<XenotypeDef>("xenotypeRestricted");
            bool added = restricted.Add(barred);
            List<string> keys = town.xenoKeys;
            List<float> shares = town.xenoShares;
            CompSettlementLife map = TownMixScope.MapTown;
            try
            {
                town.xenoKeys = new List<string> { barred.defName, XenotypeDefOf.Baseliner.defName };
                town.xenoShares = new List<float> { 0.5f, 0.5f };
                TownMixScope.MapTown = town;
                Dictionary<XenotypeDef, float> avail = PawnGenerator.XenotypesAvailableFor(kind, null, town.Settlement.Faction);
                WChk("h2", avail.ContainsKey(XenotypeDefOf.Baseliner), "the baseliner is not among the xenotypes available to the town's people");
                WChk("h2", !avail.ContainsKey(barred), $"{barred.defName}, which no human may be, is among the xenotypes available to the town's people");
            }
            finally
            {
                TownMixScope.MapTown = map;
                town.xenoKeys = keys;
                town.xenoShares = shares;
                if (added) restricted.Remove(barred);
            }
            return null;
        }
    }
}
