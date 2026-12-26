using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// Riders: a town's warlord rides out with one NPC war band at a time. The band carries the figure's id (<see cref="WorldParty.lw_figureId"/>) and nothing else is stored, so a
    /// party's removal frees its rider by itself. A figure rides while it is alive and a live party carries its id. Play only: every entry is off in history, with the setting off or for a save prepared for
    /// removal.
    /// </summary>
    public static class Riders
    {
        /// <summary>Counters for the tests and the life log (game time only, never saved).</summary>
        internal static int StatAssigned, StatSwapped;

        /// <summary>The mod runs in this world and the clock is not in history.</summary>
        internal static bool EntryAllowed => LivingWorldComponent.Instance is { preparedForRemoval: false } && !SimClock.InHistory;

        public static bool Active => LivingWorldMod.Settings.figures && LivingWorldMod.Settings.bounties && EntryAllowed;

        /// <summary>The live party that carries the figure, or null (also null while riders are off).</summary>
        public static WorldParty PartyOf(Figure f)
        {
            if (f == null || !Active) return null;
            for (int i = 0; i < WorldParty.All.Count; i++)
            {
                WorldParty p = WorldParty.All[i];
                if (!p.Destroyed && p.lw_figureId == f.id) return p;
            }
            return null;
        }

        public static bool Riding(Figure f) => f != null && f.Alive && PartyOf(f) != null;

        public static bool RidesElsewhere(Figure f, int partyId) => PartyOf(f) is WorldParty p && p.ID != partyId;

        public static Figure RiderOf(WorldParty p) => p == null || p.lw_figureId < 0 || !Active ? null : AliveById(p.lw_figureId);

        /// <summary>The figure an encounter or raid context carries, if it is of the context's faction.</summary>
        public static Figure RiderOf(IncidentContext ctx)
        {
            if (ctx == null || ctx.lw_figureId < 0 || !Active) return null;
            Figure f = AliveById(ctx.lw_figureId);
            return f != null && f.factionId == ctx.factionId ? f : null;
        }

        private static Figure AliveById(int id)
        {
            Figure f = Figures.ById(id);
            return f != null && f.Alive ? f : null;
        }

        /// <summary>An NPC band too weak for its warlord to be there when the colony meets it (Figures.WarbandArrived's points bar).</summary>
        private static bool BelowBar(WorldParty p) => p.deferredParms == null && p.strength < Tuning.T.warlordMinPoints;

        /// <summary>
        /// An NPC band sets out from <paramref name="from"/>: the town's warlord rides with it if they are free, not sworn to a feud, not riding with another band, and of the band's and the town's faction (a
        /// conquered town lends nobody), and the band reaches the warlord bar. No random numbers.
        /// </summary>
        public static bool Assign(WorldParty p, Settlement from)
        {
            if (p == null || from == null || !Active || p.Faction == null || from.Faction != p.Faction) return false;
            if (BelowBar(p)) return false;
            Figure f = Figures.FindFor(from.ID, FigureRole.Warlord, p.Faction.loadID);
            if (f == null || !f.Available || f.FeudOpen || PartyOf(f) != null) return false;
            p.lw_figureId = f.id;
            StatAssigned++;
            return true;
        }

        /// <summary>The figure no longer rides: every party that carries it is freed of it.</summary>
        public static void Release(Figure f)
        {
            if (f == null) return;
            for (int i = 0; i < WorldParty.All.Count; i++)
                if (WorldParty.All[i].lw_figureId == f.id) WorldParty.All[i].lw_figureId = -1;
        }

        /// <summary>Daily: a rider that is not alive, not listed or with a band below the bar is freed; with riders off, every one is.</summary>
        public static void Reconcile(LivingWorldComponent comp)
        {
            bool active = Active;
            for (int i = 0; i < WorldParty.All.Count; i++)
            {
                WorldParty p = WorldParty.All[i];
                if (p.lw_figureId < 0) continue;
                if (!active || BelowBar(p) || !comp.figures.Exists(f => f.id == p.lw_figureId && f.Alive)) p.lw_figureId = -1;
            }
        }

        /// <summary>A sworn avenger on the way to the colony: whether they lead the raid is only known when it arrives (Figures.WarbandArrived's fighter bar).</summary>
        internal static bool MeansToLead(WorldParty p, Figure f) => f.FeudOpen && p.deferredParms != null;

        /// <summary>The band's inspect line: who leads it and the price on them; null without a rider.</summary>
        public static string InspectLine(WorldParty p)
        {
            Figure f = RiderOf(p);
            if (f == null) return null;
            string line = (MeansToLead(p, f) ? "LW_Rider_InspectAvenger" : "LW_Rider_Inspect").Translate(f.name, f.RoleLabel).Resolve();
            if (Bounties.For(f) is Bounty b) line += " " + "LW_Rider_Bounty".Translate(b.reward, b.posterName ?? "?").Resolve();
            return line;
        }

        /// <summary>The march alert's clause on who leads the band (and the price on them); empty without a rider.</summary>
        public static string AlertClause(WorldParty p)
        {
            Figure f = RiderOf(p);
            if (f == null) return "";
            string clause = "LW_SiegeAlert_Rider".Translate(f.name, f.RoleLabel).Resolve();
            if (Bounties.For(f) is Bounty b) clause += "LW_SiegeAlert_RiderBounty".Translate(b.posterName ?? "?", b.reward, f.name).Resolve();
            return clause;
        }
    }
}
