using System;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// A colonist who leaves for the world (banished, gave up, left behind) goes home, when they have a home town and it still belongs to their
    /// people. The game would give them a random people at the same moment; whoever has no such home gets that as before. Nothing keeps them but the
    /// game's own list of the world's people.
    /// </summary>
    internal static class Leavers
    {
        private static PawnRoot RootOf(Pawn p) =>
            Current.ProgramState == ProgramState.Playing && Hostages.EntryAllowed && p?.RaceProps?.Humanlike == true && !p.IsSubhuman ? Roots.Of(p) : null;

        /// <summary>Nobody else has a claim on them: no caravan, pod, kidnapper or quest, and no people that only lent them to the colony.</summary>
        private static bool Free(Pawn p) => Find.WorldPawns.GetSituation(p) == WorldPawnSituation.Free && !p.HasExtraHomeFaction();

        /// <summary>Just before the game picks a people for whoever walked off the map or was left on one that closed. Without a people they are only the
        /// colony's concern when it banished them: a slave who was sold has none either.</summary>
        internal static void Notify_PassingToWorld(Pawn p)
        {
            if (RootOf(p) is not { } root) return;
            bool banished = p.Faction == null && root.castOut;
            if ((banished || p.Faction == Faction.OfPlayer) && Free(p)) GoHome(p, root, banished, Held(p));
        }

        /// <summary>Still a prisoner or a slave when they are gone: they broke out. The game clears this for whoever is let go, and with every change of people.</summary>
        internal static bool Held(Pawn p) => p.IsPrisoner || p.IsSlave;

        /// <summary>From a caravan they are gone at once. At home they still have to walk off the map, perhaps after a reload.</summary>
        internal static void Notify_Banished(Pawn p)
        {
            if (RootOf(p) is not { } root) return;
            if (p.Spawned) root.castOut = p.Faction == null;
            else if (Free(p)) GoHome(p, root, banished: true, fled: false);
        }

        /// <summary>They have another people, or the colony sold them: it is no longer the banishing that sends them away.</summary>
        internal static void Notify_OtherFate(Pawn p)
        {
            if (Current.ProgramState == ProgramState.Playing && LivingWorldComponent.Instance != null && Roots.Of(p) is { } root) root.castOut = root.waiting = root.fled = false;
        }

        internal static void RetryHomes(LivingWorldComponent comp)
        {
            foreach (Figure f in comp.figures)
                if (f.waitingFrom.Valid && f.homeId < 0 && f.Available)
                    Kin.FindRefuge(f, f.waitingFrom, -1, f.pawn.Faction);
            foreach (PawnRoot root in comp.roots)
            {
                if (!root.waiting) continue;
                (bool banished, bool fled) = (root.castOut, root.fled);
                root.waiting = root.castOut = root.fled = false;
                if (root.pawn is { Dead: false, Discarded: false } p && p.Faction?.loadID == root.factionId && Free(p))
                    GoHome(p, root, banished, fled);
            }
        }

        private static void GoHome(Pawn p, PawnRoot root, bool banished, bool fled)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (Commissions.IssuerTown(root.settlementId, comp.FactionById(root.factionId)) is not { } town) return;
            Faction people = town.Faction;
            if (p.Faction != people) p.SetFaction(people);
            if (p.Faction != people) return;
            // Whoever leaves over the map's edge walks home (Story/Homeward.cs); shut gates are then a destination like any other.
            if (!fled && Homeward.TryPlan(p, root, town, banished)) return;
            if (Sickness.Shut(town.GetComponent<CompSettlementLife>()))
            {
                root.waiting = true;
                root.castOut = banished;
                root.fled = fled;
                Figures.ResetCache();
                return;
            }
            ArrivedHome(p, town, banished, root.capturedTick < 0 ? null : root.capturedTick, root.arrivalFaith, fled, walked: false);
            root.arrivalFaith = null;
            root.capturedTick = -1;
        }

        /// <summary>One of the colony's lives in the town now: the town hears of a banishing, the faith they carry counts, they are a known
        /// person of the town with a line in the Chronicle. At once (as before) or the day they walked there.</summary>
        internal static void ArrivedHome(Pawn p, Settlement town, bool banished, int? capturedTick, string arrivalFaith, bool fled, bool walked)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Faction people = town.Faction;
            if (banished) Homeward.Part("news", () => Prisoners.SetNews(town.ID, people, CaptiveNews.CastOut));
            string key = walked ? (banished ? "LW_Homeward_ArrivedBanished" : "LW_Homeward_Arrived") : (banished ? "LW_Left_Banished" : "LW_Left_Home");
            Homeward.Part("message", () => MessageLines.Send(key.Translate(p.Named("PAWN"), town.Label.Named("TOWN")).Resolve(), town, MessageTypeDefOf.NeutralEvent));
            if (!fled) Homeward.Part("faith", () => FaithSpread.CameHome(p, town, capturedTick, arrivalFaith));
            Figure known = null;
            Homeward.Part("known person", () => known = Figures.RegisterFormer(p, town));
            ChronicleEventDef def = LWChronicleDefOf.LW_ColonistWentHome;
            // Not an entry of the colony's own: these count as renown, and sending people away earns none.
            Homeward.Part("chronicle line", () => Figures.AddDeed(known, comp.chronicle.RecordIfAvailable(def, def.text.Formatted((p.Name?.ToStringFull ?? p.LabelShort).Named("NAME"),
                Faction.OfPlayer.Name.Named("COLONY"), town.Label.Named("TOWN"), people.Name.Named("FACTION")).Resolve(), people, wo: town, silent: true)));
        }
    }

    /// <summary>Whoever is banished from a caravan has a random people when the game's method ends; at home they have none until they leave the map.</summary>
    [HarmonyPatch(typeof(PawnBanishUtility), nameof(PawnBanishUtility.Banish), typeof(Pawn), typeof(PlanetTile), typeof(bool))]
    public static class Patch_PawnBanishUtility_Banish
    {
        /// <summary>A prisoner can be sent away too, and is none of the colony's people.</summary>
        public static void Prefix(Pawn pawn, out bool __state) => __state = pawn?.Faction is { IsPlayer: true };

        public static void Postfix(Pawn pawn, bool __state)
        {
            if (!__state) return;
            try { Leavers.Notify_Banished(pawn); }
            catch (Exception e) { LWLog.ErrorOnce("banished colonist: " + e, 0x4c570f12); }
        }
    }
}
