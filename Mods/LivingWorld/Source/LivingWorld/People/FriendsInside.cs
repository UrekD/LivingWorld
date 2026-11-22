using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// Captives the colony set free (<see cref="FigureRole.Freed"/> figures) who live in a hostile town keep part of its defence away from the gate when the
    /// colony attacks it, and send word when its map is made. A colonist's home town or parent's town being attacked is felt as a memory; a parent who dies
    /// when the colony destroys their town is felt harder. The figure itself is never on the map. No state is saved: credit is read from the chronicle, the
    /// rest lives in statics that the world's component resets.
    /// </summary>
    public static class FriendsInside
    {
        /// <summary>Test counter: messages the attack's memories sent.</summary>
        internal static int StatAttackMessages;

        /// <summary>The map the colony's last attack was acted on (one assault is one map); -1 when none or no map.</summary>
        private static int lastAttackMapId = -1;
        /// <summary>The town the colony is destroying right now (set by <see cref="PlayerDeeds"/> around the news of its fall), else -1.</summary>
        private static int playerRazeTownId = -1;
        private static readonly List<string> buffer = new List<string>();

        // ---- Who is inside ----

        /// <summary>The share of a hostile town's defence that this many friends keep away from the gate.</summary>
        internal static float ShareFor(int friends) =>
            friends <= 0 ? 0f : Math.Min(Tuning.T.friendsMaxShare, Tuning.T.friendsPerFigure * friends);

        /// <summary>Why the friends do nothing against this town's map (null: they apply). Hostility is read at map generation.</summary>
        internal static string SkipReason(Settlement s)
        {
            if (!LivingWorldMod.Settings.friendsInside) return "setting";
            if (!LivingWorldMod.Settings.figures) return "figures";
            if (LivingWorldComponent.TestNoSim || LivingWorldComponent.Instance == null) return "off";
            if (SimClock.InHistory) return "history";
            if (s.Faction == null || s.Faction.IsPlayer) return "owner";
            if (!s.Faction.HostileTo(Faction.OfPlayer)) return "peaceful";
            if (Tributaries.RecordFor(s.ID) != null) return "tributary";
            return null;
        }

        /// <summary>A freed captive of this town, in it right now (not visiting, travelling, captured or reserved), still of its faction. Cheap checks first.</summary>
        internal static bool IsInside(Figure f, Settlement s) =>
            f.role == FigureRole.Freed && f.homeId == s.ID && f.Available && f.pawn.Faction == s.Faction;

        /// <summary>The friends inside the town, in figure id order.</summary>
        internal static List<Figure> InsideOf(Settlement s)
        {
            var list = new List<Figure>();
            foreach (Figure f in LivingWorldComponent.Instance.figures)
                if (IsInside(f, s)) list.Add(f);
            return list;
        }

        /// <summary>The inspect line naming the friends inside, or null (not eligible, none, no cut the map would make, or an error).</summary>
        internal static string InspectLine(CompSettlementLife life)
        {
            try
            {
                Settlement s = life.Settlement;
                if (!TownMaps.Eligible(s) || SkipReason(s) != null) return null;
                buffer.Clear();
                foreach (Figure f in LivingWorldComponent.Instance.figures)
                    if (IsInside(f, s)) buffer.Add(f.pawn.LabelShort);
                if (buffer.Count == 0) return null;
                // Only a cut the map will make is promised (a maker's floor or a gap between ranges can leave none).
                float share = ShareFor(buffer.Count);
                float? basePts = TownMaps.PlannedPoints(life), reduced = TownMaps.PlannedPoints(life, null, share);
                if (!basePts.HasValue || !reduced.HasValue) return null;
                TownMaps.FriendPoints(basePts.Value, reduced.Value, share, out float cut, out _);
                return cut > 0f ? "LW_Inspect_FriendsInside".Translate(string.Join(", ", buffer)).Resolve() : null;
            }
            catch (Exception e)
            {
                LWLog.ErrorOnce("friends inside, inspect line: " + e, 0x4c57f1e0);
                return null;
            }
        }

        // ---- The letter ----

        /// <summary>Whether a chronicle entry already credits this friend for helping against this town (entries of the colony's are never pruned and are saved).</summary>
        internal static bool Credited(Figure f, int townId)
        {
            foreach (ChronicleEntry e in LivingWorldComponent.Instance.chronicle.entries)
                if (e.def == LWChronicleDefOf.LW_FriendsInside && e.worldObjectId == townId && e.figures != null && e.figures.Contains(f.id)) return true;
            return false;
        }

        /// <summary>
        /// The letter that word came out of the town (every time). The chronicle entry and the deeds are for the friends who have not helped against this town
        /// before, so renown cannot be farmed; null when there is none.
        /// </summary>
        internal static ChronicleEntry SendLetter(Settlement s, List<Figure> friends, float cut)
        {
            string names = GenText.ToCommaList(friends.Select(f => f.name), useAnd: true);
            Find.LetterStack.ReceiveLetter("LW_FriendsInsideLabel".Translate(s.Label.Named("TOWN")),
                "LW_FriendsInsideText".Translate(names.Named("NAMES"), s.Label.Named("TOWN"), cut.ToStringPercent().Named("SHARE")),
                LetterDefOf.PositiveEvent, new LookTargets(s), s.Faction);
            List<Figure> fresh = friends.Where(f => !Credited(f, s.ID)).ToList();
            if (fresh.Count == 0) return null;
            string freshNames = GenText.ToCommaList(fresh.Select(f => f.name), useAnd: true);
            ChronicleEventDef def = LWChronicleDefOf.LW_FriendsInside;
            ChronicleEntry e = LivingWorldComponent.Instance.chronicle.Record(def, def.text.Formatted(freshNames.Named("NAMES"), s.Label.Named("SETTLEMENT"),
                s.Faction.Name.Named("FACTION"), Faction.OfPlayer.Name.Named("COLONY")).Resolve(), Faction.OfPlayer, s.Faction, wo: s, involvesPlayer: true, silent: true);
            foreach (Figure f in fresh) Figures.AddDeed(f, e);
            return e;
        }

        // ---- The colony attacks ----

        /// <summary>Why the colony's attack on this town is not felt (null: act). One assault is one map: a later caravan, pod wave or shuttle into the same map is a repeat.</summary>
        internal static string AttackSkipReason(Settlement s)
        {
            if (s == null) return "null";
            if (s.Destroyed) return "destroyed"; // GravshipUtility.SettleTile calls the attack's relations after it destroys the settlement
            if (s.Faction == null || s.Faction.IsPlayer) return "owner";
            if (Current.ProgramState != ProgramState.Playing || LivingWorldComponent.Instance == null || LivingWorldComponent.TestNoSim) return "off";
            if (!LivingWorldMod.Settings.friendsInside) return "setting";
            if (SimClock.InHistory) return "history";
            // Every attack path generates the map in the tick of its first call; generationTick is saved, so a reload cannot repeat it either.
            if (s.HasMap && (s.Map.generationTick != GenTicks.TicksGame || s.Map.uniqueID == lastAttackMapId)) return "repeat";
            return null;
        }

        /// <summary>The colonists who can take home news to heart (the filter of <see cref="Roots.Notify"/>), over every map and caravan.</summary>
        private static List<Pawn> Colonists()
        {
            var list = new List<Pawn>();
            foreach (Pawn p in PawnsFinder.AllMapsCaravansAndTravellingTransporters_Alive_FreeColonists.ToList())
                if (p != null && !p.Dead && p.Faction == Faction.OfPlayer && p.needs?.mood != null) list.Add(p);
            return list;
        }

        /// <summary>The colony attacked a town: a colonist whose parent lives there takes it hard, one who came from there takes it to heart. No RNG is drawn.</summary>
        internal static void Notify_ColonyAttacked(Settlement s)
        {
            if (AttackSkipReason(s) != null) return;
            lastAttackMapId = s.HasMap ? s.Map.uniqueID : -1;
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            int homes = 0, kins = 0;
            foreach (Pawn colonist in Colonists())
            {
                // The parent's town counts more than the colonist's own roots; nothing is removed (an older memory may be about another town).
                var kin = new List<Figure>();
                if (LivingWorldMod.Settings.figures)
                    foreach (Figure k in comp.figures)
                        if (k.role == FigureRole.Kin && k.homeId == s.ID && k.Alive && k.kinOfId == colonist.thingIDNumber) kin.Add(k);
                MemoryThoughtHandler memories = colonist.needs.mood.thoughts.memories;
                if (kin.Count > 0)
                {
                    foreach (Figure k in kin) memories.TryGainMemory(LWThoughtDefOf.LW_AttackedKinHome, k.pawn);
                    Messages.Message("LW_AttackedKinHomeMsg".Translate(colonist.Named("PAWN"), kin[0].pawn.Named("KIN"), s.Label.Named("TOWN")), colonist, MessageTypeDefOf.NegativeEvent);
                    StatAttackMessages++;
                    kins++;
                    continue;
                }
                foreach (PawnRoot r in comp.roots)
                {
                    if (r.pawn != colonist || r.settlementId != s.ID) continue;
                    memories.TryGainMemory(LWThoughtDefOf.LW_AttackedMyHome);
                    Messages.Message("LW_AttackedMyHomeMsg".Translate(colonist.Named("PAWN"), s.Label.Named("TOWN")), colonist, MessageTypeDefOf.NegativeEvent);
                    StatAttackMessages++;
                    homes++;
                    break;
                }
            }
            if (Testing.AutoTest.Active) Log.Message($"[LivingWorld:friends] attacked {s.LabelCap}: home={homes} kin={kins}");
        }

        // ---- A parent dies when the colony destroys their town ----

        /// <summary>Opens the scope of the colony's destruction of a town (<see cref="PlayerDeeds"/>); returns the one it replaces.</summary>
        internal static int EnterPlayerRaze(int townId)
        {
            int previous = playerRazeTownId;
            playerRazeTownId = townId;
            return previous;
        }

        internal static void ExitPlayerRaze(int previous) => playerRazeTownId = previous;

        /// <summary>Why this death is not the colony's destruction of a parent's town (null: act). A figure never dies on a town map in v1: the scope is the cause.</summary>
        internal static string KinFellSkipReason(Figure f, Pawn p)
        {
            if (f.role != FigureRole.Kin) return "role";
            if (LivingWorldComponent.Instance == null || LivingWorldComponent.Instance.world != Find.World || LivingWorldComponent.TestNoSim) return "off";
            if (!LivingWorldMod.Settings.friendsInside) return "setting";
            if (!LivingWorldMod.Settings.figures) return "figures";
            if (SimClock.InHistory) return "history";
            if (playerRazeTownId < 0 || playerRazeTownId != f.homeId) return "cause"; // an NPC raze, or an unrelated death while an assault map is open
            if (p.MapHeld != null) return "on map";
            return null;
        }

        /// <summary>A figure died: a parent killed by the colony's destruction of their town replaces the "we attacked" memory with the stronger one. Never throws.</summary>
        internal static void Notify_FigureDied(Figure f, Pawn p)
        {
            try
            {
                if (KinFellSkipReason(f, p) != null) return;
                foreach (Pawn colonist in Colonists())
                {
                    if (colonist.thingIDNumber != f.kinOfId) continue;
                    MemoryThoughtHandler memories = colonist.needs.mood.thoughts.memories;
                    memories.RemoveMemoriesOfDefWhereOtherPawnIs(LWThoughtDefOf.LW_AttackedKinHome, p);
                    memories.TryGainMemory(LWThoughtDefOf.LW_KinFellInOurAttack, p);
                    break;
                }
            }
            catch (Exception e)
            {
                LWLog.ErrorOnce("friends inside, kin death: " + e, 0x4c57f1e2);
            }
        }

        // ---- Lifecycle ----

        /// <summary>A new world (new game or load) and a save prepared for removal: nothing pending, no scope, no last attack.</summary>
        internal static void ResetStatics()
        {
            TownMaps.ClearFriendsPending();
            playerRazeTownId = -1;
            lastAttackMapId = -1;
        }

        /// <summary>The three thoughts of this feature go from every pawn, so a save loaded without the mod has no unknown ThoughtDef from it.</summary>
        internal static void Notify_PreparedForRemoval(LivingWorldComponent comp)
        {
            ResetStatics();
            foreach (Pawn p in PawnsFinder.AllMapsWorldAndTemporary_Alive.ToList())
            {
                MemoryThoughtHandler memories = p.needs?.mood?.thoughts?.memories;
                if (memories == null) continue;
                memories.RemoveMemoriesOfDef(LWThoughtDefOf.LW_AttackedMyHome);
                memories.RemoveMemoriesOfDef(LWThoughtDefOf.LW_AttackedKinHome);
                memories.RemoveMemoriesOfDef(LWThoughtDefOf.LW_KinFellInOurAttack);
            }
        }
    }

    /// <summary>
    /// The colony attacked a settlement (every entry of every attack path calls this; a hostile faction's relations do not change). Not a Settlement
    /// (a site) is ignored by the cast.
    /// </summary>
    [HarmonyPatch(typeof(SettlementUtility), nameof(SettlementUtility.AffectRelationsOnAttacked))]
    public static class Patch_SettlementUtility_AffectRelationsOnAttacked_Friends
    {
        public static void Postfix(MapParent mapParent)
        {
            try
            {
                FriendsInside.Notify_ColonyAttacked(mapParent as Settlement);
            }
            catch (Exception e)
            {
                LWLog.ErrorOnce("friends inside, attack: " + e, 0x4c57f1e1);
            }
        }
    }
}
