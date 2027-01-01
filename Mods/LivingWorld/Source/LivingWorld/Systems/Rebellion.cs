using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// A deeply unhappy town of a large faction rises up and becomes a new faction (same kind of people), at war with
    /// its old masters. Renews a world that would otherwise only lose factions. Capped per game.
    /// </summary>
    public static class Rebellion
    {
        /// <summary>At most one new faction (rebellion or contested succession) in this time, so the world keeps renewing.</summary>
        public const int GapTicks = GenDate.TicksPerYear * 2;
        /// <summary>The unrest from which a town may rise, and at which one whose rising is paid for does (<see cref="Rising"/>).</summary>
        public const float RiseUnrest = 0.6f;

        /// <summary>The gap between risings now: shorter while one faction holds more than the coalition limit of the towns (anti-snowball, Diplomacy.CoalitionLimit).</summary>
        public static int Gap(LivingWorldComponent comp) =>
            !Tuning.Inert && Tuning.T.rebellionGapTopYears > 0 && Diplomacy.TopTownShare(comp, out _) > Diplomacy.CoalitionLimit(comp) ? Tuning.T.rebellionGapTopYears * GenDate.TicksPerYear : GapTicks;

        public static bool CanRise(LivingWorldComponent comp) => FactionState.Since(SimClock.Now, comp.lastRebellionTick) >= Gap(comp);

        // The daily lists can still include towns captured or razed earlier in the same step.
        internal static bool OwnedTown(CompSettlementLife town, Faction parent) =>
            parent is { defeated: false } && town?.Active == true && town.Settlement.Faction == parent;

        internal static int OwnedTownCount(FactionState fs)
        {
            int count = 0;
            foreach (CompSettlementLife town in fs.settlements)
                if (OwnedTown(town, fs.faction)) count++;
            return count;
        }

        public static void DailyStep(LivingWorldComponent comp, float pace)
        {
            if (!LivingWorldMod.Settings.allowConquest) return;
            Rising.DailyStep(comp); // the ones paid for need no dice; the draws below are the same without one
            foreach (CompSettlementLife s in comp.activeSettlements)
            {
                if (s.unrest < RiseUnrest || !s.Active) continue;
                Faction f = s.Settlement.Faction;
                if (TiedDown(s.Settlement, f)) continue;
                FactionState fs = comp.StateFor(f);
                if (fs == null || !Rand.Chance(0.004f * pace * (s.unrest - 0.5f) * 10f)) continue;
                // An occupied town returns to its founders if they still exist; otherwise a big faction's town breaks away.
                Faction founders = s.Occupied ? comp.FactionById(s.originalFactionId) : null;
                if (CanTakeBack(founders, f))
                {
                    Liberate(comp, s, f, founders);
                    return;
                }
                // Its founders fell for good (their claims and their liberation ended with them): the town's people may rise as a restored people of the founders' kind.
                if (!Tuning.Inert && founders is { defeated: true } fallen && s.Occupied && Tuning.T.restoredRiseFactor > 0f && CanSplit(fallen.def) && CanRise(comp)
                    && Rand.Chance(Tuning.T.restoredRiseFactor))
                {
                    Rise(comp, s, f, fallen: fallen);
                    return;
                }
                if (!CanRise(comp) || OwnedTownCount(fs) < 5 || !CanSplit(f.def)) continue;
                Rise(comp, s, f);
                return; // one per day at most
            }
        }

        /// <summary>A town no rising can take from its owner now.</summary>
        internal static bool TiedDown(Settlement s, Faction owner) =>
            owner.def.permanentEnemy || Sickness.Shut(s.GetComponent<CompSettlementLife>()) || Tributaries.HeldFor(s) != null || SettlementOps.Protected(s) || !SettlementOps.CanFall(s);

        /// <summary>The founders of an occupied town still live and are the occupier's enemies: a rising gives it back to them.</summary>
        internal static bool CanTakeBack(Faction founders, Faction occupier) =>
            founders != null && !founders.defeated && founders.HostileTo(occupier) && !founders.def.permanentEnemy;

        /// <param name="backed">The colony paid for it: the chronicle says so, and its people from there know it.</param>
        internal static void Liberate(LivingWorldComponent comp, CompSettlementLife s, Faction occupier, Faction founders, bool backed = false)
        {
            Settlement town = s.Settlement;
            string name = town.Label;
            HistoryTotals.Liberations++;
            if (s.Occupied) HistoryTotals.LiberationsOccupied++;
            Faiths.Notify_Uprising(s);
            SettlementOps.Capture(town, founders);
            Faiths.Notify_Rebelled(s);
            s.unrest = 0.1f;
            s.garrison = s.population * 1.5f;
            ChronicleEventDef def = backed ? LWChronicleDefOf.LW_RisingBacked : LWChronicleDefOf.LW_TownLiberated;
            string colony = backed ? Faction.OfPlayer.Name : ""; // a rising of the past has no colony to name
            comp.chronicle.Record(def, def.text.Formatted(name.Named("SETTLEMENT"), occupier.Name.Named("OCCUPIER"), founders.Name.Named("FOUNDERS"), colony.Named("COLONY")).Resolve(),
                founders, occupier, town, involvesPlayer: backed);
            Roots.Notify(town, HomeNews.Helped, colonyDidIt: backed);
        }

        /// <summary>
        /// Only ordinary faction kinds split or arrive anew: humanlike, visible, settling the planet's surface, no fixed name,
        /// no royal titles (the Empire), not everyone's enemy (pirates: a split starts a war, and theirs could never end).
        /// Not "required at game start": that excluded every outlander faction.
        /// </summary>
        public static bool CanSplit(FactionDef def) =>
            def.humanlikeFaction && !def.isPlayer && !def.hidden && (!def.permanentEnemy || Tuning.Inert) && def.fixedName == null && def.settlementGenerationWeight > 0f && !def.HasRoyalTitles
            && (def.layerWhitelist.NullOrEmpty() || def.layerWhitelist.Contains(PlanetLayerDefOf.Surface)) && (def.layerBlacklist == null || !def.layerBlacklist.Contains(PlanetLayerDefOf.Surface));

        /// <summary>A town breaks away under a rival claimant (contested succession); the war carries the given cause. A deposed
        /// ruling house may lead it: its line goes on there.</summary>
        public static void Secede(LivingWorldComponent comp, CompSettlementLife s, Faction parent, string cause, string claimantHouse = null, int claimantGenerations = 0) =>
            Rise(comp, s, parent, cause, claimantHouse, claimantGenerations);

        /// <summary>
        /// A new faction of the given kind, with its own ideology and leader but no settlement yet: generated hidden (so the
        /// generator places no random settlement), then made visible.
        /// </summary>
        public static Faction CreateFaction(FactionDef def)
        {
            Faction f;
            using (FactionNaming.Scope(def))
            using (HistoryPeople.WorldsFaithsOnly())
                f = FactionGenerator.NewGeneratedFaction(Find.WorldGrid.Surface, new FactionGeneratorParms(def, IdeoParms(def), hidden: true));
            HistoryPeople.Notify_RulerMade(f);
            FactionNaming.EnsureUnique(f);
            // A hidden faction reuses a registered ideo (vanilla's pick does not look at the removal queue): the one it got is held now.
            Faiths.Claim(f.ideos?.PrimaryIdeo);
            Find.FactionManager.Add(f);
            f.hidden = null; // the generator already made a leader
            return f;
        }

        /// <summary>What a new faction of the kind is made with for its ideology (a faith handed to it is checked against the same).</summary>
        internal static IdeoGenerationParms IdeoParms(FactionDef def) =>
            new IdeoGenerationParms(def, forceNoExpansionIdeo: false, null, null, name: def.ideoName, styles: def.styles, deities: def.deityPresets,
                hidden: def.hiddenIdeo, description: def.ideoDescription, forcedMemes: def.forcedMemes, classicExtra: false, forceNoWeaponPreference: false,
                forNewFluidIdeo: false, fixedIdeo: def.fixedIdeo, requiredPreceptsOnly: def.requiredPreceptsOnly);

        private static void Rise(LivingWorldComponent comp, CompSettlementLife s, Faction parent, string cause = null, string claimantHouse = null, int claimantGenerations = 0, Faction fallen = null)
        {
            if (!OwnedTown(s, parent) || !comp.HasIds(2)) return; // the uprising and its war both need an ID
            Faction rebels = CreateFaction(fallen?.def ?? parent.def);
            if (!Tuning.Inert) rebels.color = SplitFactions.ChooseColor(rebels, parent, fallen);
            Settlement town = s.Settlement;
            string townName = town.Label;
            if (s.Occupied) HistoryTotals.RisingsOccupied++;
            Faiths.Notify_Uprising(s);
            s.unrest = 0.1f;
            s.prosperity = Mathf.Clamp01(s.prosperity + 0.1f);
            SettlementOps.Capture(town, rebels);
            Faiths.Notify_Rebelled(s);
            // These people chose this: the town is the rebels' own, not occupied.
            s.unrest = 0.1f;
            s.originalFactionId = rebels.loadID;
            s.occupiedSinceTicks = -1;
            // The rebels inherit their people's friends and enemies, start neutral with the colony, and fight their old masters.
            foreach (Faction other in Find.FactionManager.AllFactionsListForReading)
            {
                if (other == rebels || other == parent || other.def.hidden || rebels.RelationWith(other, allowNull: true) == null) continue;
                int target = other.IsPlayer ? 0 : parent.BaseGoodwillWith(other);
                int delta = target - rebels.BaseGoodwillWith(other);
                if (delta != 0) rebels.TryAffectGoodwillWith(other, delta, canSendMessage: false, canSendHostilityLetter: false);
            }
            rebels.TryAffectGoodwillWith(parent, rebels.GoodwillToMakeHostile(parent), canSendMessage: false, canSendHostilityLetter: false);
            comp.rebellions++;
            comp.lastRebellionTick = SimClock.Now;
            // The claimant of a deposed house leads the breakaway (a freshly made leader nobody knows: safe to name).
            if (claimantHouse != null && rebels.leader?.Name is NameTriple nt && nt.IsValid && !RememberMeCompat.Returned(rebels.leader))
                rebels.leader.Name = new NameTriple(nt.First, nt.Nick == nt.Last ? claimantHouse : nt.Nick == nt.First ? null : nt.Nick, claimantHouse);
            Rulers.InitNewFaction(comp, rebels);
            if (claimantHouse != null && comp.StateFor(rebels) is FactionState rfs && rfs.house == claimantHouse) rfs.houseGenerations = claimantGenerations + 1;
            FactionState rs = comp.StateFor(rebels);
            if (claimantHouse != null) Houses.Carry(comp.StateFor(parent), rs, claimantHouse);
            if (rs != null)
            {
                rs.treasury = 300f;
                if (!Tuning.Inert)
                {
                    rs.splitDisposition = SplitFactions.Choose(rebels.loadID);
                    rs.splitOriginTile = town.Tile;
                }
            }
            ChronicleEventDef def2 = fallen != null ? LWChronicleDefOf.LW_FactionRestored : LWChronicleDefOf.LW_Rebellion;
            string risen = fallen != null
                ? def2.text.Formatted(townName.Named("SETTLEMENT"), parent.Name.Named("OCCUPIER"), fallen.Name.Named("FALLEN"), rebels.Name.Named("REBELS")).Resolve()
                : def2.text.Formatted(townName.Named("SETTLEMENT"), parent.Name.Named("PARENT"), rebels.Name.Named("REBELS")).Resolve();
            ChronicleEntry e = comp.chronicle.Record(def2, risen, rebels, parent, town);
            if (fallen != null) DeepTotals.Restored++;
            LegendRecords.Add(comp, LegendKind.Rise, rebels, fallen ?? parent, town.Tile.tileId, townName, fallen != null ? "restored" : "split", causeId: fallen != null ? LegendRecords.FallOf(comp, fallen.loadID) : -1);
            // Born enemies keep their hostility without a war record outside the inert compatibility path. An occupier that lost its last town is no enemy any more.
            War w = !Tuning.Inert && (parent.defeated || Diplomacy.BornEnemy(rebels, parent))
                ? null
                : Diplomacy.StartWar(comp, rebels, parent, cause ?? "LW_WarCause_Rebellion".Translate().Resolve(), ancient: false, announce: false);
            if (w != null) w.chronicleId = e.id;
            if (!Tuning.Inert) InheritWars(comp, rebels, parent);
            LWLog.Message($"rebellion: {townName} of {parent.Name} became {rebels.Name}");
        }

        /// <summary>The enemies the rebels took over are at war with them from the first day, with the reason told (the daily reconciliation would not know it).</summary>
        private static void InheritWars(LivingWorldComponent comp, Faction rebels, Faction parent)
        {
            foreach (FactionState fs in comp.livingStates)
            {
                Faction other = fs.faction;
                if (other == rebels || other == parent || !Diplomacy.Diplomatic(other) || !rebels.HostileTo(other) || !parent.HostileTo(other)) continue;
                if (Diplomacy.BornEnemy(other, rebels)) continue;
                Diplomacy.StartWar(comp, other, rebels, "LW_WarCause_Inherited".Translate(parent.Name).Resolve(), ancient: false, announce: true, neutral: true);
            }
        }
    }
}
