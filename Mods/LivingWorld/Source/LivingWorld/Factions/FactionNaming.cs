using System;
using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.Grammar;

namespace LivingWorld
{
    /// <summary>
    /// Names of the factions Living World makes (<see cref="Rebellion.CreateFaction"/>) never fail. Vanilla tries 150 times for a name nobody holds, then logs
    /// "Could not get new name" and hands back the duplicate: a faction kind with one fixed name (VFE Classical's republics) does that for every second faction of
    /// its kind, and a small deity pool does it for ideologies. Inside <see cref="Scope"/> the same tries run in the same order (so every draw stays vanilla's),
    /// without the error; <see cref="EnsureUnique"/> then numbers what is still a duplicate ("Western Republic 2").
    /// </summary>
    public static class FactionNaming
    {
        /// <summary>The faction name maker of the open scope; null outside one.</summary>
        internal static RulePackDef maker;

        /// <summary>Times the faction-namer branch ran out of tries (tests read deltas; never reset).</summary>
        internal static int StatFallbacks;

        private sealed class Token : IDisposable
        {
            private readonly RulePackDef previous;
            private bool disposed;

            public Token(RulePackDef previous) => this.previous = previous;

            public void Dispose()
            {
                if (disposed) return;
                disposed = true;
                maker = previous;
            }
        }

        /// <summary>Opens the naming scope for a new faction of this kind; nests, and restores the outer one when disposed.</summary>
        internal static IDisposable Scope(FactionDef def)
        {
            var token = new Token(maker);
            maker = def?.factionNameMaker;
            return token;
        }

        /// <summary>
        /// A faction whose name is taken by another visible faction (vanilla's set, ordinal) is numbered: "Name 2", "Name 3", the first free one. A faction with no name (or an
        /// empty one) gets its kind's label, numbered the same way when that is taken. A name nobody else holds stays.
        /// </summary>
        public static void EnsureUnique(Faction f)
        {
            if (f == null) return;
            string current = f.HasName ? f.Name : null;
            bool named = !current.NullOrEmpty();
            string name = named ? current : f.def.LabelCap.ToString();
            bool Free(string candidate)
            {
                foreach (Faction other in Find.FactionManager.AllFactionsVisible)
                    if (other != f && string.Equals(other.Name, candidate, StringComparison.Ordinal)) return false;
                return true;
            }
            if (Free(name))
            {
                if (!named) f.Name = name;
                return;
            }
            f.Name = Numbered(name, Free, Find.FactionManager.AllFactionsVisible.Count() + 2);
        }

        private const int NumberedCap = 10000;
        private static bool capLogged;

        /// <summary>
        /// The name with one trailing " number" taken off, then the first of "name 2", "name 3", … the predicate accepts, up to <paramref name="limit"/>. A caller whose names
        /// come from a finite set passes its size plus two, which always reaches a free one; the default cap is for a validator that may reject everything (one error, the stem is returned).
        /// </summary>
        internal static string Numbered(string name, Predicate<string> free, int limit = NumberedCap)
        {
            string stem = name ?? "";
            int space = stem.LastIndexOf(' ');
            if (space > 0 && space < stem.Length - 1 && stem.Skip(space + 1).All(char.IsDigit)) stem = stem.Substring(0, space);
            for (int i = 2; i <= limit; i++)
            {
                string candidate = stem + " " + i;
                if (free == null || free(candidate)) return candidate;
            }
            if (!capLogged)
            {
                capLogged = true;
                LWLog.Error($"no free numbered name for '{stem}' within {limit}: the name is left as it is");
            }
            return stem;
        }
    }

    /// <summary>The prefix of <c>NameGenerator.GenerateName</c> that never returns a duplicate for what Living World makes (inside <see cref="FactionNaming.Scope"/> only).</summary>
    [HarmonyPatch(typeof(NameGenerator), nameof(NameGenerator.GenerateName), typeof(GrammarRequest), typeof(Predicate<string>), typeof(bool), typeof(string), typeof(string))]
    public static class Patch_NameGenerator_GenerateName_Fallback
    {
        static bool Prefix(GrammarRequest request, Predicate<string> validator, bool appendNumberIfNameUsed, string rootKeyword, string untranslatedRootKeyword, ref string __result)
        {
            // One static compare outside a scope. Inside it only two kinds of request are ours: the faction's own namer (the same tries in the same order as vanilla, so the draws
            // are vanilla's, and the duplicate vanilla returns after them without its error) and a deity's name (the same tries, then a numbered name). Everything else is vanilla's.
            RulePackDef scope = FactionNaming.maker;
            if (scope == null || appendNumberIfNameUsed || validator == null) return true;
            bool factionNamer = request.Includes.Contains(scope);
            if (!factionNamer && rootKeyword != "r_deityName") return true;
            untranslatedRootKeyword ??= rootKeyword;
            string text = "ErrorName";
            for (int i = 0; i < 150; i++)
            {
                text = GenText.CapitalizeAsTitle(GrammarResolver.Resolve(rootKeyword, request, null, forceLog: false, untranslatedRootKeyword));
                if (!validator(text)) continue;
                __result = text;
                return false;
            }
            if (factionNamer)
            {
                FactionNaming.StatFallbacks++;
                __result = text;
            }
            else __result = FactionNaming.Numbered(text, validator);
            return false;
        }
    }
}
