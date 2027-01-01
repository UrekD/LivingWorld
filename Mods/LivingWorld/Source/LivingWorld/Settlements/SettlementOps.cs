using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>Changes of ownership and existence: founding, capture, razing, faction defeat.</summary>
    public static partial class SettlementOps
    {
        private static readonly AccessTools.FieldRef<Settlement, Material> cachedMat = AccessTools.FieldRefAccess<Settlement, Material>("cachedMat");
        private static readonly AccessTools.FieldRef<WorldObject, Material> expandingMat = AccessTools.FieldRefAccess<WorldObject, Material>("expandingMaterial");

        /// <summary>Settlements the simulation must not take or destroy: player maps, towns a live quest refers to.</summary>
        public static bool Protected(Settlement s) => s.Destroyed || !s.Spawned || s.HasMap || QuestRelated(s);

        /// <summary>The rule before deep history (kept for the inert test run): hidden, permanently hostile and "required" kinds keep their last town, and nobody falls in history.</summary>
        private static bool LegacyMustSurvive(Faction f) => !Tributaries.WasClient(f) && (f.def.requiredCountAtGameStart > 0 || f.def.hidden || f.def.permanentEnemy);

        public static int SettlementCount(Faction f)
        {
            int n = 0;
            foreach (Settlement s in Find.WorldObjects.Settlements)
                // Empire Refactored player colonies are never counted for a faction (Compat/EmpireCompat).
                if (s.Faction == f && !EmpireCompat.IsForeignManagedColony(s)) n++;
            return n;
        }

        /// <summary>
        /// Whether a faction may lose its last settlement: a client of the colony may (as ever: its only town can be liberated); a hidden or permanently hostile kind may not;
        /// a kind the game requires (<c>requiredCountAtGameStart</c> = R) may when at least R other living factions of the same kind exist (so a kind at exactly its required
        /// count keeps its last faction, and one with splinters or extras does not keep all of them); any other kind may.
        /// </summary>
        public static bool CanLoseLastTown(Faction f)
        {
            if (Tributaries.WasClient(f)) return true;
            FactionDef def = f.def;
            if (def.hidden || def.permanentEnemy) return false;
            int required = def.requiredCountAtGameStart;
            if (required <= 0) return true;
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp == null) return false;
            int others = 0;
            foreach (FactionState fs in comp.livingStates)
                if (fs.faction != f && fs.faction != null && fs.faction.def == def && !fs.faction.defeated && fs.settlements.Count > 0 && !Tributaries.WasClient(fs.faction)) others++;
            return others >= required;
        }

        /// <summary>
        /// A faction with one town left may lose it: the per-kind rule, and in history not in its first years (WorldHistory.InGrace: none at all in a short one), and never down to the
        /// floor of living factions (refused and counted). Nobody has lost a town before the player arrives in a short history.
        /// </summary>
        private static bool MayLoseLastTown(Faction f)
        {
            if (Tuning.Inert) return !(SimClock.InHistory || LegacyMustSurvive(f));
            if (SimClock.InHistory && WorldHistory.InGrace) return false;
            if (!CanLoseLastTown(f)) return false;
            if (SimClock.InHistory && WorldHistory.AtFloor())
            {
                WorldHistory.StatFloorRefused++; // counts the queries the floor refused (every caller of CanFall asks), not the falls it prevented
                return false;
            }
            return true;
        }

        /// <summary>Could this settlement change hands or be destroyed now?</summary>
        public static bool CanFall(Settlement s) =>
            LivingWorldMod.Settings.allowConquest && !Protected(s)
            && !(SettlementCount(s.Faction) <= 1 && !MayLoseLastTown(s.Faction));

        public static Settlement Found(Faction f, PlanetTile tile, float population)
        {
            var s = (Settlement)WorldObjectMaker.MakeWorldObject(tile.LayerDef.SettlementWorldObjectDef);
            s.SetFaction(f);
            s.Tile = tile;
            s.Name = SettlementNameGenerator.GenerateSettlementName(s);
            Find.WorldObjects.Add(s);
            CompSettlementLife life = s.GetComponent<CompSettlementLife>();
            if (life != null)
            {
                SettlementEconomy.Seed(life, population);
                life.prosperity = 0.4f;
                life.garrison = population;
                for (int i = 0; i < life.stock.Length; i++) life.stock[i] *= 0.3f;
            }
            return s;
        }

        /// <summary>The settlement now belongs to the conqueror: keeps its id, name and people (who resent it).</summary>
        /// <summary>The faction's largest settlement (its seat).</summary>
        public static Settlement CapitalOf(Faction f)
        {
            FactionState fs = LivingWorldComponent.Instance?.StateFor(f);
            CompSettlementLife best = null;
            if (fs != null)
                foreach (CompSettlementLife s in fs.settlements)
                    if (s.Active && s.Settlement.Faction == f && (best == null || s.population > best.population)) best = s;
            return best?.Settlement;
        }

        internal static bool IsCapital(Settlement s) => s.Faction is { IsPlayer: false } f && CapitalOf(f) == s;

        /// <summary>A capital fell: its ruler may die with it. Quiet succession (no vanilla letters for distant rulers).</summary>
        public static void Notify_CapitalFell(Settlement s, Faction loser, Faction conqueror)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (!Tuning.Inert && comp?.StateFor(loser) is FactionState fell) fell.capitalFellTick = SimClock.Now;
            Pawn leader = loser?.leader;
            // Only a ruler living quietly off-map: not one held by the player, in a caravan or pod, or wanted by a quest.
            if (leader == null || leader.Dead || leader.Spawned || !Find.WorldPawns.Contains(leader) || Find.QuestManager.IsReservedByAnyQuest(leader) || leader.IsPrisonerOfColony || leader.IsCaravanMember()
                || !Rand.Chance(0.5f)) return;
            // In history the ruler dies like anyone: one with ties to the colony (kin, a figure, a quest) is spared the death a landing colonist would feel, and stays in power.
            if (!Tuning.Inert && SimClock.InHistory && !Rulers.Mortal(leader)) return;
            string name = leader.Name?.ToStringFull ?? leader.LabelShort;
            string title = loser.LeaderTitle;
            int oldId = leader.thingIDNumber;
            loser.leader = null; // no "leader died" letter: the chronicle tells it
            if (Testing.DeterminismLog.Enabled) Testing.DeterminismLog.Note($"capital {loser.loadID} before kill");
            // History made no pawn deaths before deep history: the ruler was deposed and lived on as a free world pawn, which the generator could pick again as the successor.
            if (Tuning.Inert ? !SimClock.InHistory : true) leader.Kill(null);
            Find.WorldPawns.ForcefullyKeptPawns.Remove(leader); // leaders are kept forever; a fallen one need not be
            try { Rulers.ReplaceLeader(loser, leader); }
            catch (System.Exception e) when (!Tuning.Inert)
            {
                // A kind the game can make no leader for: the town still falls, and the next load looks for a leader again.
                LWLog.Warning($"no new leader for {loser.Name} after the fall of {s.Label}: {e}");
            }
            HistoryPeople.Notify_RulerMade(loser);
            if (Testing.DeterminismLog.Enabled) Testing.DeterminismLog.Note($"capital {loser.loadID} heir {loser.leader?.Name?.ToStringFull} pool {Find.WorldPawns.AllPawnsAlive.Count}");
            ChronicleEventDef def = LWChronicleDefOf.LW_RulerFell;
            comp.chronicle.Record(def, def.text.Formatted(name.Named("NAME"), title.Named("TITLE"), loser.Name.Named("FACTION"), s.Label.Named("SETTLEMENT"),
                (conqueror?.Name ?? "?").Named("CONQUEROR")).Resolve(), loser, conqueror, s);
            FactionState fs = comp.StateFor(loser);
            if (fs != null)
            {
                // Narrative sees the new leader next day and chronicles the succession from this one.
                fs.lastLeaderThingId = oldId;
                fs.lastLeaderName = name;
                fs.warWeariness = UnityEngine.Mathf.Clamp01(fs.warWeariness + 0.2f);
            }
        }

        /// <param name="ownershipFirst">The town changes hands before the ruler's fall and the faction's progress are applied (a transaction that retries
        /// the capture sees the new owner and does not apply them twice). Everything else is the same.</param>
        public static void Capture(Settlement s, Faction conqueror, bool ownershipFirst = false) => Capture(s, conqueror, ownershipFirst, null);

        /// <param name="wasCapital">Whether the town was its owner's capital when the battle for it began (its losses can hide that); null: as it stands now.</param>
        /// <param name="takenBy">Whose victory it was, when that is not the new owner (the colony takes a town and leaves it its freedom).</param>
        internal static void Capture(Settlement s, Faction conqueror, bool ownershipFirst, bool? wasCapital, Faction takenBy = null)
        {
            CompSettlementLife life = s.GetComponent<CompSettlementLife>();
            Peoples.Notify_Capturing(life);
            Faction loser = s.Faction;
            takenBy ??= conqueror;
            void ChangeOwner()
            {
                s.SetFaction(conqueror);
                if (life != null && s.Faction != loser)
                {
                    Sickness.ChangedOwner(life);
                    (life.captiveNews, life.captiveNewsTick) = (CaptiveNews.None, FactionState.Never);
                }
            }
            bool capital = wasCapital ?? IsCapital(s);
            if (ownershipFirst) ChangeOwner();
            if (capital) Notify_CapitalFell(s, loser, takenBy);
            Rulers.Notify_Captured(LivingWorldComponent.Instance, conqueror, loser);
            KnowHow.Notify_Captured(LivingWorldComponent.Instance, conqueror, loser);
            if (!ownershipFirst) ChangeOwner();
            ClearTintCaches(s);
            s.trader?.TryDestroyStock();
            s.previouslyGeneratedInhabitants.Clear();
            Find.World.renderer.Notify_StaticWorldObjectPosChanged();
            if (life != null && life.initialized)
            {
                life.unrest = Mathf.Clamp01(life.unrest + 0.5f);
                life.prosperity = Mathf.Clamp01(life.prosperity - 0.2f);
                life.population = Tuning.Inert ? life.population * 0.85f : Mathf.Max(Tuning.T.minPopulation, life.population * 0.85f); // a captured village is not left below the smallest a town can be
                if (life.originalFactionId < 0 && loser != null) life.originalFactionId = loser.loadID;
                // Taken back by its founders: no longer occupied.
                life.occupiedSinceTicks = life.originalFactionId == conqueror.loadID ? -1 : SimClock.Now;
                life.risingUntil = -1; // the silver was paid against the owner it had
                SettlementEconomy.RecomputeProfile(life);
            }
            CheckDefeated(loser, takenBy, loser != null && takenBy != null && loser.def == takenBy.def ? FallCause.Absorbed : FallCause.Conquered);
        }

        internal static void ClearTintCaches(Settlement town)
        {
            cachedMat(town) = null;
            expandingMat(town) = null;
        }

        public static DestroyedSettlement Raze(Settlement s, Faction destroyer, FallCause cause = FallCause.Razed) => Raze(s, destroyer, cause, null);

        internal static DestroyedSettlement Raze(Settlement s, Faction destroyer, FallCause cause, bool? wasCapital)
        {
            Faction loser = s.Faction;
            if (wasCapital ?? IsCapital(s)) Notify_CapitalFell(s, loser, destroyer);
            PlanetTile tile = s.Tile;
            var ruin = (DestroyedSettlement)WorldObjectMaker.MakeWorldObject(tile.LayerDef.DestroyedSettlementWorldObjectDef);
            ruin.Tile = tile;
            ruin.SetFaction(loser);
            System.Collections.Generic.List<RuinFind> finds = Tuning.Inert ? null : RuinExpeditions.CaptureGoods(s);
            s.Destroy();
            Find.WorldObjects.Add(ruin);
            LegendRecord legend = null;
            if (!Tuning.Inert && loser != null)
                legend = LegendRecords.Add(LivingWorldComponent.Instance, LegendKind.Ruin, loser, destroyer,
                    tile.tileId, s.Label, detail: cause.ToString());
            RuinExpeditions.RecordRaze(LivingWorldComponent.Instance, ruin, legend, finds);
            CheckDefeated(loser, destroyer, cause);
            return ruin;
        }

        /// <summary>No settlement left on any layer: the faction is defeated (vanilla only does this for player attacks).</summary>
        public static void CheckDefeated(Faction loser, Faction by, FallCause cause = FallCause.Conquered)
        {
            if (loser == null || loser.defeated || SettlementCount(loser) > 0) return;
            loser.defeated = true;
            RecordFall(loser, by, cause);
        }

        // A mapped base can fall before the first full index rebuild. Respect the same last-row winner as the index.
        internal static FactionState StateAtDefeat(LivingWorldComponent comp, Faction loser) =>
            comp.ExistingStateFor(loser) ?? comp.factionStates.FindLast(s => s?.factionId == loser.loadID);

        internal static string DefeatText(Faction loser, Faction by) => by == null && !SimClock.InHistory
            ? "LW_Silent_Defeat".Translate(loser.Name.Named("FACTION")).Resolve()
            : LWChronicleDefOf.LW_FactionDefeated.text.Formatted(loser.Name.Named("FACTION"), (by?.Name ?? "?").Named("BY")).Resolve();

        /// <summary>The caller observed the transition to defeated, including vanilla's last-base victory.</summary>
        internal static void RecordFall(Faction loser, Faction by, FallCause cause)
        {
            HistoryTotals.Defeated++;
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            foreach (War w in comp.wars)
                if (w.Active && w.Involves(loser.loadID)) Diplomacy.EndWar(w, "LW_WarEnd_Destroyed".Translate(loser.Name).Resolve());
            ChronicleEventDef def = LWChronicleDefOf.LW_FactionDefeated;
            comp.chronicle.RecordIfAvailable(def, DefeatText(loser, by), loser, by);
            if (Tuning.Inert) return;
            // A fallen people's ruler is no longer kept in the world forever; the fall is a legend, and ends the claims and the liberation of its towns (both need a living claimant).
            if (loser.leader != null) Find.WorldPawns.ForcefullyKeptPawns.Remove(loser.leader);
            FactionState fs = StateAtDefeat(comp, loser);
            if (fs != null)
            {
                fs.retiredYear = LegendRecords.YearNow();
                if (cause == FallCause.Conquered && KnowHow.InDarkAge(fs)) cause = FallCause.Collapsed; // a realm already in its dark age
            }
            LegendRecords.Add(comp, LegendKind.Fall, loser, by, detail: cause.ToString());
        }
    }

    /// <summary>How a faction came to fall (a <see cref="LegendKind.Fall"/> record's detail).</summary>
    public enum FallCause : byte { Conquered, Razed, Absorbed, Collapsed, Silent, Abandoned }
}
