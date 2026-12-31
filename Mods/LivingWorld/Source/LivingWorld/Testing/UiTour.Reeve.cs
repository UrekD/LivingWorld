using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace LivingWorld.Testing;

public static partial class UiTour
{
    private static void AddReevePages()
    {
        Recent("reeve-choose", p =>
        {
            UnderReeve(p);
            StorytellerDef reeve = Reeve.Def;
            var page = new Page_SelectStorytellerInGame();
            p.Open(page);
            // The game's page is 764 px high and does not shrink: centred on the tour's 720 px its title starts above the screen, which fails the step.
            // 3 px lower both the title and the close button's text are on it.
            page.windowRect.y = -19f;
            // Whole: a description taller than the game's 160 px gets a scroll bar there.
            p.Need(reeve.label, reeve.description);
            p.Verify = () => p.Require(Reeve.Is(Find.Storyteller.def) && reeve.portraitLargeTex != null && reeve.portraitTinyTex != null,
                "The Reeve is not chosen, or has no portrait");
        });
        Recent("reeve-region", p =>
        {
            UnderReeve(p);
            var (comp, home, range) = ReeveColony();
            var towns = new List<Reeve.TownTerms>();
            Reeve.GatherTies(comp, home, range, towns);
            // The nearest town that counts becomes a friend; without one, the nearest that better relations would bring.
            CompSettlementLife friend = (towns.Count > 0 ? towns : Reeve.ColdTowns(comp, home.Tile, home, range)).OrderBy(t => t.Distance).FirstOrDefault().Town
                ?? throw new InvalidOperationException("no town in reach can be a friend");
            Relate(p, friend.Settlement.Faction, 60);
            float fame = friend.fame;
            p.Undo(() => friend.fame = fame);
            friend.fame = 0.5f;
            if (comp.ExistingStateFor(friend.Settlement.Faction) is { } state)
            {
                int pact = state.tradePactUntil;
                p.Undo(() => state.tradePactUntil = pact);
                state.tradePactUntil = GenTicks.TicksGame + GenDate.TicksPerYear;
            }
            ReevePage(p, comp, home, range, ties => ties.towns > 0 && ties.Factor(Tuning.T) > 0f);
        });
        Recent("reeve-region-alone", p =>
        {
            UnderReeve(p);
            var (comp, home, range) = ReeveColony();
            var towns = new List<Reeve.TownTerms>();
            Reeve.GatherTies(comp, home, range, towns);
            foreach (Faction f in towns.Select(t => t.Town.Settlement.Faction).Distinct().ToList()) Relate(p, f, -20);
            p.Need("LW_Reeve_NoTowns".Translate().Resolve());
            ReevePage(p, comp, home, range, ties => ties.towns == 0);
        });
    }

    /// <summary>The Reeve tells the story for the step; the storyteller of the tour's game comes back with its own comps.</summary>
    private static void UnderReeve(TourPage p)
    {
        Storyteller teller = Find.Storyteller;
        StorytellerDef was = teller.def;
        void Choose(StorytellerDef def)
        {
            if (teller.def == def) return;
            teller.def = def;
            teller.Notify_DefChanged();
        }
        p.Undo(() => Choose(was));
        Choose(Reeve.Def ?? throw new InvalidOperationException("no def of The Reeve"));
    }

    private static (LivingWorldComponent comp, Map home, float range) ReeveColony()
    {
        Map home = Neighbourhood.Home ?? throw new InvalidOperationException("no colony on the surface");
        return (LivingWorldComponent.Instance, home, Neighbourhood.RadiusNoStore(home.Tile, Neighbours.Range));
    }

    /// <summary>Sets a faction's goodwill for the picture, no enemy any more. The fields only: the game stands still, and nobody is told of a change that is taken back.</summary>
    private static void Relate(TourPage p, Faction f, int goodwill)
    {
        foreach (FactionRelation side in new[] { f.RelationWith(Faction.OfPlayer), Faction.OfPlayer.RelationWith(f) })
        {
            var (oldGoodwill, oldKind) = (side.baseGoodwill, side.kind);
            p.Undo(() => (side.baseGoodwill, side.kind) = (oldGoodwill, oldKind));
            side.baseGoodwill = goodwill;
            if (oldKind == FactionRelationKind.Hostile) side.kind = FactionRelationKind.Neutral;
        }
    }

    /// <summary>The Region page with every line of The Reeve in view, as the page itself makes them.</summary>
    private static void ReevePage(TourPage p, LivingWorldComponent comp, Map home, float range, Predicate<Reeve.Ties> staged)
    {
        var lines = new List<string>();
        Page_Region.ReeveLines(comp, home, Tuning.T, lines);
        p.Need(lines.ToArray());
        var page = ChronicleShot<Page_Region>(p);
        p.Verify = () =>
        {
            p.Require(Reeve.OwnsCommerce(comp), "The Reeve does not own the traders and visitors");
            p.Require(staged(Reeve.GatherTies(comp, home, range)), "the towns in reach are not as staged");
            p.Require(page.reeveLines.SequenceEqual(lines), "other lines: " + string.Join(" / ", page.reeveLines));
        };
    }
}
