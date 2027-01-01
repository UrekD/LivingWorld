using System;
using System.Reflection;
using HarmonyLib;
using Verse;

namespace LivingWorld;

// Remember Me? gives a generated pawn the name, face and past of a colonist from an old save. The player knows them, so they keep their
// name and their place in a group. That mod saves who they are, Living World only asks.
internal static class RememberMeCompat
{
    internal const string PackageId = "frbyyy.rememberme";
    internal const string Book = "PastLives.GameComponent_PastLives";

    /// <summary>Asks that mod about one pawn; null without it. Tests put a stand-in here.</summary>
    internal static Func<Pawn, bool> Known;

    internal static bool Active => Known != null;

    internal static void Init()
    {
        if (ModLister.GetActiveModWithIdentifier(PackageId, ignorePostfix: true) == null) return;
        Known = Bind(AccessTools.TypeByName(Book));
        if (!Active) Changed();
    }

    /// <summary>A past colonist that Remember Me? brought back in this game.</summary>
    internal static bool Returned(Pawn pawn) => pawn != null && Known != null && Known(pawn);

    internal static Func<Pawn, bool> Bind(Type book)
    {
        PropertyInfo instance = book?.GetProperty("Instance", BindingFlags.Static | BindingFlags.DeclaredOnly | BindingFlags.Public | BindingFlags.NonPublic);
        MethodInfo entry = ExactMethod.Find(book, "EntryFor", typeof(Pawn));
        if (instance?.PropertyType != book || instance?.GetMethod == null || entry == null || entry.ReturnType.IsValueType) return null;
        return pawn =>
        {
            try
            {
                return instance.GetValue(null) is { } current && entry.Invoke(current, new object[] { pawn }) != null;
            }
            catch (Exception e)
            {
                Known = null; // one warning, not one for every pawn
                Changed(e);
                return false;
            }
        };
    }

    private static void Changed(Exception e = null) =>
        LWLog.Warning("Remember Me? has changed. Past colonists it brings back may be renamed for a ruling house or make room for somebody Living World knows."
            + (e == null ? "" : " " + (e.InnerException ?? e)));
}
