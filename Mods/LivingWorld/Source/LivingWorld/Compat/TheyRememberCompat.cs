using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// They Remember tells how a prisoner was let go, and by whom: the release in the Chronicle, which their town retells, says so. The other
    /// way round, a prisoner who goes home by ransom or by peace is known to it, since it has neither. By reflection, through its public API
    /// only; without that mod nothing happens.
    /// </summary>
    public static class TheyRememberCompat
    {
        internal const string PackageId = "reziro.theyremember";

        private static Func<Pawn, Pawn, string, string, float, string, bool> remember;

        /// <summary>Who let the last prisoner go: its see-off is told right after, without a name.</summary>
        private static (int prisonerId, string warden) last = (-1, null);

        internal static bool Active => remember != null;

        /// <summary>Test seam: the last prisoner it told us of, as let go by somebody.</summary>
        internal static bool ToldOf(Pawn p) => p != null && last.prisonerId == p.thingIDNumber;

        public static void Init(Harmony harmony)
        {
            if (ModLister.GetActiveModWithIdentifier(PackageId, ignorePostfix: true) == null) return;
            Type api = AccessTools.TypeByName("TheyRemember.Api");
            EventInfo remembered = api?.GetEvent("OnRemembered"), seeOff = api?.GetEvent("OnSeeOff");
            MethodInfo call = AccessTools.Method(api, "Remember", new[] { typeof(Pawn), typeof(Pawn), typeof(string), typeof(string), typeof(float), typeof(string) });
            Delegate onRemembered = Handler(remembered, nameof(Remembered)), onSeeOff = Handler(seeOff, nameof(SeenOff));
            if (call?.ReturnType != typeof(bool) || onRemembered == null || onSeeOff == null)
            {
                LWLog.Warning("They Remember is active but its interface has changed; towns do not hear how their people were released, and it does not know of ransoms and peace");
                return;
            }
            remember = (Func<Pawn, Pawn, string, string, float, string, bool>)Delegate.CreateDelegate(typeof(Func<Pawn, Pawn, string, string, float, string, bool>), call);
            remembered.AddEventHandler(null, onRemembered);
            seeOff.AddEventHandler(null, onSeeOff);
            LWLog.Message("They Remember detected: towns hear how their people were released, and it knows who went home by ransom or by peace");
        }

        private static Delegate Handler(EventInfo source, string method) => source == null ? null
            : Delegate.CreateDelegate(source.EventHandlerType, AccessTools.Method(typeof(TheyRememberCompat), method), throwOnBindFailure: false);

        /// <summary>Its record of a release: "liberated" by a friend, or "walkedout".</summary>
        internal static void Remembered(Pawn who, Pawn whom, string kind, int id)
        {
            if (kind is not ("liberated" or "walkedout") || who == null || whom == null) return;
            last = (who.thingIDNumber, whom.LabelShort);
            Farewell(who, kind == "liberated" ? 1 : 0);
        }

        /// <summary>The see-off it follows with: 1 as a friend, 0 let go, -1 with a grudge.</summary>
        internal static void SeenOff(Pawn who, int positivity, IReadOnlyList<(string label, float quality)> rows)
        {
            if (ToldOf(who)) Farewell(who, positivity);
        }

        private static void Farewell(Pawn who, int positivity)
        {
            if (!Hostages.EntryAllowed || Prisoners.RecordOf(who) is not PrisonerRecord r) return;
            r.lw_farewell = (positivity > 0 ? "LW_Farewell_Friend" : positivity < 0 ? "LW_Farewell_Grudge" : "LW_Farewell_LetGo")
                .Translate(last.warden.Named("WARDEN"), who.LabelShort.Named("NAME")).Resolve();
        }

        /// <summary>A prisoner is about to go home by ransom or by peace, still in the cells: that mod keeps them, as somebody the colonist they
        /// think best of let go. No friend and no grudge: they were paid for. Whoever is their friend already stays one.</summary>
        internal static void Known(Pawn prisoner)
        {
            if (!Active || prisoner?.relations == null || prisoner.MapHeld is not { } map || prisoner.relations.DirectRelations.Any(l => l.def.defName == "TR_Liberator")) return;
            try
            {
                Pawn closest = null;
                int best = int.MinValue;
                foreach (Pawn c in map.mapPawns.FreeColonistsSpawned)
                {
                    int opinion = prisoner.relations.OpinionOf(c);
                    if (closest != null && opinion <= best) continue;
                    (closest, best) = (c, opinion);
                }
                if (closest != null) remember(prisoner, closest, "walkedout", null, 1f, "urekd.livingworld");
            }
            catch (Exception e)
            {
                LWLog.ErrorOnce("They Remember, a prisoner going home: " + e, 0x4c571a01);
            }
        }
    }
}
