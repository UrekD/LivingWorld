using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// Mods Living World does not work with (specs/compat-wave-d.md, decision 6): a second world simulation (Rim War, The News: World Affairs, RimPacts), or one that blocks war bands (World Domination Experimental),
    /// and any other mod's replacement of the three incident workers we swap. Nothing is switched off: the settings window shows each line in red, and one letter says so each time
    /// the game starts. Nothing is saved (the letter stays in the save's archive, which is harmless).
    /// </summary>
    public static class IncompatibleMods
    {
        internal sealed class Conflict
        {
            public string key, name, reasonKey;
            public string[] packageIds;
        }

        internal static readonly Conflict[] Known =
        {
            new Conflict { key = "rimwar", name = "Rim War", reasonKey = "LW_Conflict_RimWar", packageIds = new[] { "myszsoda.rimwar", "torann.rimwar" } },
            new Conflict { key = "wdx", name = "World Domination Experimental", reasonKey = "LW_Conflict_WorldDomination", packageIds = new[] { "tsa.worlddominationexperimental" } },
            new Conflict { key = "thenews", name = "The News: World Affairs", reasonKey = "LW_Conflict_TheNews", packageIds = new[] { "xwe1ss.thenews" } },
            new Conflict { key = "rimpacts", name = "RimPacts", reasonKey = "LW_Conflict_RimPacts", packageIds = new[] { "wowgag.rimpacts" } },
        };

        /// <summary>Test hooks: keys of <see cref="Known"/> that count as active, and worker types that count as integrated (not foreign).</summary>
        internal static readonly HashSet<string> TestActive = new HashSet<string>();
        internal static readonly HashSet<Type> TestIntegrated = new HashSet<Type>();
        /// <summary>Whether this application session sent its letter (not saved: a new start sends one again).</summary>
        internal static bool LetterSent;

        private static List<string> lines;

        public static IEnumerable<string> ActiveKeys() =>
            Known.Where(c => TestActive.Contains(c.key) || c.packageIds.Any(id => ModLister.GetActiveModWithIdentifier(id, ignorePostfix: true) != null)).Select(c => c.key);

        /// <summary>The incidents whose worker we swap, with the worker vanilla gives them and ours.</summary>
        private static IEnumerable<(IncidentDef def, Type vanilla, Type ours)> Swapped()
        {
            yield return (IncidentDefOf.RaidEnemy, typeof(IncidentWorker_RaidEnemy), typeof(IncidentWorker_RaidEnemy_LW));
            yield return (IncidentDefOf.TraderCaravanArrival, typeof(IncidentWorker_TraderCaravanArrival), typeof(IncidentWorker_TraderCaravanArrival_LW));
            yield return (IncidentDefOf.VisitorGroup, typeof(IncidentWorker_VisitorGroup), typeof(IncidentWorker_VisitorGroup_LW));
        }

        /// <summary>The worker type another mod put on one of the three incidents, or null: the type is not vanilla's exact one, not ours and not one we work through (Hospitality's visitors travel).</summary>
        internal static Type ForeignWorker(IncidentDef def)
        {
            Type t = def?.workerClass;
            if (t == null) return null;
            foreach ((IncidentDef d, Type vanilla, Type ours) in Swapped())
            {
                if (d != def) continue;
                if (t == vanilla || t == ours || TestIntegrated.Contains(t) || (HospitalityCompat.Active && t == HospitalityCompat.VisitorWorkerType)) return null;
                return t;
            }
            return null;
        }

        /// <summary>The name of the mod a type came from: its content pack, else the assembly (vanilla's is Assembly-CSharp).</summary>
        private static string OwnerOf(Type t)
        {
            ModContentPack pack = LoadedModManager.RunningMods.FirstOrDefault(m => m.assemblies?.loadedAssemblies?.Contains(t.Assembly) == true);
            return pack?.Name ?? t.Assembly.GetName().Name;
        }

        /// <summary>The red lines of the settings window and the letter: each active conflict's reason, then each foreign worker. Cached until <see cref="Invalidate"/>.</summary>
        public static List<string> Lines()
        {
            if (lines != null) return lines;
            var result = new List<string>();
            HashSet<string> active = ActiveKeys().ToHashSet();
            foreach (Conflict c in Known)
                if (active.Contains(c.key)) result.Add(c.reasonKey.Translate().ToString());
            foreach ((IncidentDef def, _, _) in Swapped())
                if (ForeignWorker(def) is Type foreign)
                    result.Add("LW_Conflict_Worker".Translate(OwnerOf(foreign).Named("MOD"), def.defName.Named("DEF")).ToString());
            return lines = result;
        }

        internal static void Invalidate() => lines = null;

        /// <summary>The game is ready: one letter per application session when anything conflicts. Returns the letter, or null when none was due.</summary>
        internal static Letter Notify_GameReady()
        {
            List<string> now = Lines();
            if (now.Count == 0 || LetterSent) return null;
            Letter letter = LetterMaker.MakeLetter("LW_Conflict_LetterLabel".Translate(), "LW_Conflict_LetterText".Translate(string.Join("\n", now.Select(l => "- " + l)).Named("LIST")), LetterDefOf.NegativeEvent);
            Find.LetterStack.ReceiveLetter(letter);
            LetterSent = true;
            return letter;
        }
    }

    /// <summary>The conflict letter, once the game is up (the letter stack is not ready inside FinalizeInit itself).</summary>
    [HarmonyPatch(typeof(Game), nameof(Game.FinalizeInit))]
    public static class Patch_Game_FinalizeInit_Conflicts
    {
        static void Postfix() => LongEventHandler.ExecuteWhenFinished(Notify);

        private static void Notify()
        {
            try
            {
                IncompatibleMods.Notify_GameReady();
            }
            catch (Exception e)
            {
                LWLog.Warning("conflict notice failed: " + e.Message);
            }
        }
    }
}
