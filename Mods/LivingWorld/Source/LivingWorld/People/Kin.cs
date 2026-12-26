using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI.Group;

namespace LivingWorld
{
    /// <summary>
    /// Colonists have family in the world: someone who joins from a real town may leave a parent there (a world pawn
    /// with a vanilla parent relation, kept as a Figure of that town). The parent can come along with that town's
    /// visitors (a family reunion), and what befalls the town befalls them: razed, they may die (vanilla grief for the
    /// colonist) or flee to another of their people's towns.
    /// </summary>
    public static class Kin
    {
        public static int StatCreated, StatVisits;
        /// <summary>Tests: always leave a parent; always come along; die when the town falls.</summary>
        public static bool TestAlways;
        /// <summary>Tests: whether the parent dies with the razed town (null: the dice).</summary>
        internal static bool? TestDies;

        /// <summary>A colonist joined from a town: maybe a parent stays behind there.</summary>
        public static Figure CreateFor(Pawn colonist, Settlement home)
        {
            Faction f = home?.Faction;
            if (!LivingWorldMod.Settings.figures || f == null || f.IsPlayer || !colonist.RaceProps.Humanlike || colonist.relations == null || !(TestAlways || Rand.Chance(0.6f))) return null;
            // Vanilla may already have given them parents: use a living one of their people, never add a third.
            Pawn father = colonist.GetFather(), mother = colonist.GetMother();
            Pawn parent = null;
            foreach (Pawn existing in new[] { father, mother })
                if (existing != null && !existing.Dead && existing.Faction == f && Find.WorldPawns.Contains(existing) && Figures.Of(existing) == null) parent = existing;
            if (parent == null)
            {
                if (father != null && mother != null) return null;
                float age = colonist.ageTracker.AgeBiologicalYearsFloat + Rand.Range(20f, 32f);
                if (age > 90f) return null;
                PawnKindDef kind = f.def.basicMemberKind ?? f.RandomPawnKind();
                var request = new PawnGenerationRequest(kind, f, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true, canGeneratePawnRelations: false,
                    fixedBiologicalAge: age, fixedChronologicalAge: age, fixedGender: father == null ? Gender.Male : Gender.Female, fixedLastName: (colonist.Name as NameTriple)?.Last);
                parent = PawnGenerator.GeneratePawn(request);
                Find.WorldPawns.PassToWorld(parent);
                colonist.relations.AddDirectRelation(PawnRelationDefOf.Parent, parent);
            }
            Figure fig = Figures.Register(parent, FigureRole.Kin, home);
            if (fig == null) return null;
            fig.visits = 1;
            fig.kinOfId = colonist.thingIDNumber;
            Figures.Befriend(fig, colonist);
            StatCreated++;
            return fig;
        }

        /// <summary>The colonist this figure is family of, if still with the colony.</summary>
        public static Pawn ColonistOf(Figure f, Map map)
        {
            if (map == null) return null;
            foreach (Pawn c in map.mapPawns.FreeColonists)
                if (c.thingIDNumber == f.kinOfId) return c;
            return null;
        }

        /// <summary>A visit from the kin's town: the parent may come along to see their child.</summary>
        public static bool Visits(Lord lord, Settlement home)
        {
            // Any of the town's kin whose child is here (several colonists may come from one town).
            Figure f = null;
            Pawn child = null;
            foreach (Figure k in LivingWorldComponent.Instance.figures)
                if (k.role == FigureRole.Kin && k.homeId == home.ID && k.Available && !Invitations.Reserves(k) && ColonistOf(k, lord.Map) is Pawn c)
                {
                    f = k;
                    child = c;
                    break;
                }
            if (f == null || !(TestAlways || Rand.Chance(0.35f))) return false;
            Pawn stand = null;
            foreach (Pawn p in lord.ownedPawns)
                if (p.RaceProps.Humanlike && p.Spawned && !p.mindState.wantsToTradeWithColony && (stand == null || p.ageTracker.AgeBiologicalYears > stand.ageTracker.AgeBiologicalYears)) stand = p;
            if (stand == null || !Figures.Swap(lord, stand, f.pawn, asTrader: false)) return false;
            f.visits++;
            StatVisits++;
            Reunite(f.pawn, child, home, invited: false);
            return true;
        }

        internal static void Reunite(Pawn parent, Pawn child, Settlement home, bool invited)
        {
            if (parent == null || child == null || home == null) return;
            void ChildMemory() => child.needs?.mood?.thoughts?.memories?.TryGainMemory(LWThoughtDefOf.LW_FamilyVisit, parent);
            void ParentMemory() => parent.needs?.mood?.thoughts?.memories?.TryGainMemory(LWThoughtDefOf.LW_FamilyVisit, child);
            void Letter()
            {
                TaggedString text = "LW_KinVisitText".Translate(parent.Named("PARENT"), child.Named("CHILD"), home.Label.Named("HOME"));
                if (invited) text += " " + "LW_Invite_CameClause".Translate().Resolve().TrimStart();
                Find.LetterStack.ReceiveLetter("LW_KinVisitLabel".Translate(child.LabelShort), text,
                    LetterDefOf.PositiveEvent, new LookTargets(parent, child), parent.Faction);
            }
            if (invited)
            {
                Invitations.Present(ChildMemory);
                Invitations.Present(ParentMemory);
                Invitations.Present(Letter);
            }
            else
            {
                ChildMemory();
                ParentMemory();
                Letter();
            }
        }

        /// <summary>The nearest living town of the same people, by Kin's raze rule (null when there is none).</summary>
        internal static Settlement NearestOwnTown(PlanetTile from, PlanetLayer layer, int excludedId, Faction people, bool requireOpen = true)
        {
            if (people == null || !from.Valid || layer == null) return null;
            Settlement refuge = null;
            float nearest = float.MaxValue;
            // The doomed town would win at distance zero if it were not excluded.
            foreach (Settlement town in Find.WorldObjects.Settlements)
            {
                if (town.ID == excludedId || town.Tile.Layer != layer || town.Faction != people ||
                    Commissions.IssuerTown(town.ID, people) != town) continue;
                if (requireOpen && Sickness.Shut(town.GetComponent<CompSettlementLife>())) continue;
                float distance = Find.WorldGrid.ApproxDistanceInTiles(from, town.Tile);
                if (refuge == null || distance < nearest || distance == nearest && town.ID < refuge.ID)
                {
                    refuge = town;
                    nearest = distance;
                }
            }
            return refuge;
        }

        internal static Settlement FindRefuge(Figure f, PlanetTile from, int excludedId, Faction people)
        {
            PlanetLayer layer = Territory.LayerOf(from);
            Settlement home = NearestOwnTown(from, layer, excludedId, people);
            f.waitingFrom = home == null && NearestOwnTown(from, layer, excludedId, people, requireOpen: false) != null
                ? from : PlanetTile.Invalid;
            f.homeId = home?.ID ?? -1;
            if (home != null) f.homeName = home.Label;
            return home;
        }

        /// <summary>The kin's town was razed: they die there, or flee to another town of their people.</summary>
        public static void Notify_HomeRazed(Settlement s, IEnumerable<int> survivorIds = null, bool silent = false)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (!Hostages.EntryAllowed || LivingWorldMod.PreparingForRemoval) return;
            foreach (Figure f in comp.figures.ToArray())
            {
                // Only a parent living freely at home (not in a caravan, kidnapped or wanted by a quest).
                if (f.role != FigureRole.Kin || f.homeId != s.ID || !f.Available) continue;
                Pawn child = ChildAtHome(f);
                if (TestAlways || (TestDies ?? Rand.Chance(0.4f)))
                {
                    f.pawn.Kill(null);
                    // Vanilla only grieves deaths it sees; a parent dying far away gets the same thought here.
                    if (child?.needs?.mood != null && !child.needs.mood.thoughts.memories.Memories.Any(m => m.otherPawn == f.pawn && m.def.defName.Contains("Died"))
                        && PawnRelationDefOf.Parent.GetGenderSpecificDiedThought(f.pawn) is ThoughtDef grief)
                        child.needs.mood.thoughts.memories.TryGainMemory(grief, f.pawn);
                    if (child != null && silent)
                        MessageLines.Send("LW_Silent_Kin".Translate(f.pawn.Named("PARENT"), child.Named("CHILD"), s.Label.Named("HOME")).Resolve(),
                            child, MessageTypeDefOf.NegativeEvent);
                    else if (child != null)
                        Find.LetterStack.ReceiveLetter("LW_KinDiedLabel".Translate(child.LabelShort), "LW_KinDiedText".Translate(f.pawn.Named("PARENT"), child.Named("CHILD"), s.Label.Named("HOME")),
                            LetterDefOf.NegativeEvent, child);
                    continue;
                }
                if (FindRefuge(f, s.Tile, s.ID, f.pawn.Faction) is not { } refuge) continue;
                if (survivorIds == null || !survivorIds.Contains(f.id)) SayFled(f, child, s, refuge);
            }
        }

        /// <summary>The flights kept back while the parent might set out with the survivors. Who did set out has the fallen town as home again.</summary>
        internal static void TellFled(Settlement s, IEnumerable<int> survivorIds)
        {
            if (survivorIds == null) return;
            foreach (int id in survivorIds)
                if (Figures.ById(id) is { role: FigureRole.Kin, Alive: true } f && f.homeId != s.ID
                    && LivingWorldComponent.WorldObjectById(f.homeId) is Settlement refuge) SayFled(f, ChildAtHome(f), s, refuge);
        }

        private static void SayFled(Figure f, Pawn child, Settlement s, Settlement refuge)
        {
            if (child != null)
                MessageLines.Send("LW_KinFled".Translate(f.pawn.Named("PARENT"), child.Named("CHILD"), s.Label.Named("HOME"), refuge.Label.Named("REFUGE")), child, MessageTypeDefOf.NeutralEvent);
        }

        private static Pawn ChildAtHome(Figure f)
        {
            Pawn child = null;
            foreach (Map m in Find.Maps)
                if (m.IsPlayerHome && ColonistOf(f, m) is Pawn c) child = c;
            return child;
        }
    }
}
