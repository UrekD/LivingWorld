using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI.Group;

namespace LivingWorld.Testing;

/// <summary>The mercenary hire plea must say how long the fighter is away, judged against a launched party's OWN estimate (<see
/// cref="WorldParty.TicksToArrive"/>) so drift from the plea helper fails here.</summary>
public static partial class PrisonerChecks
{
    [HarmonyPatch(typeof(PrisonerChecks), nameof(Register))]
    private static class PleaDays
    {
        private static void Postfix()
        {
            if (AutoTest.Plan != "prisoners") return;
            Log.Message("[LivingWorld:test] pleaDays registered P1/P2");
            AutoTest.AfterReload.Add(() =>
            {
                DX x = DFixture(LivingWorldComponent.Instance, Neighbourhood.Home);
                if (x == null) { FixtureSkip("pleaDays", "no two-town faction"); return; }
                try
                {
                    DCase(x, "P1", () => MercenaryEstimate(x));
                    DCase(x, "P2", () => MercenaryForms(x));
                }
                finally { DRestoreWorld(x); }
            });
        }

        private static void MercenaryEstimate(DX x)
        {
            DStance(x.f, 0, false);
            // The colony needs a fighter who can be spared (BestFighter: two free grown colonists, one able to go).
            Pawn fighter = Mercenaries.BestFighter(x.map);
            for (int i = 0; fighter == null && i < 2; i++) { DColonist(x); fighter = Mercenaries.BestFighter(x.map); }
            if (fighter == null) { FixtureSkip("pleaDays", "no colonist who can be spared to fight"); return; }
            Settlement town = Commissions.IssuerTown(x.t.ID, x.f);
            if (town == null) throw new System.Exception("precondition: the staged home town is not an active issuer town");
            if (x.map.Parent is not Settlement colony) throw new System.Exception("precondition: the colony map has no settlement parent");
            WorldParty probe = WorldParty.Launch(LWPartyDefOf.LW_Envoy, Faction.OfPlayer, colony, town);
            int eta;
            try { eta = probe.TicksToArrive(); }
            finally { if (!probe.Destroyed) probe.Disband(); }
            if (eta <= 0) throw new System.Exception($"precondition: the probe party estimated no walk ({eta} ticks)");
            int days = Mathf.RoundToInt(eta / (float)GenDate.TicksPerDay);

            Pawn visitor = DSpawn(x, DFresh(x, x.f));
            Lord lord = LordMaker.MakeNewLord(x.f, new LordJob_VisitColony(x.f, x.map.Center), x.map, new[] { visitor });
            var always = (VisitorPleas.TestAlways, VisitorPleas.StatPleas);
            try
            {
                VisitorPleas.TestAlways = true;
                VisitorPleas.TryPlea(x.comp, new IncidentContext
                {
                    kind = ContextKind.Visit, factionId = x.f.loadID, originId = x.t.ID, originName = x.t.Label,
                    story = (byte)HomeStory.War, createdTicks = DNow - 4 * GenDate.TicksPerHour,
                }, lord);
                ChoiceLetter_VisitorPlea l = DNewLetters(x).OfType<ChoiceLetter_VisitorPlea>().Single();
                string text = l.OfferText.Resolve().StripTags();
                DExpect("P1", l.asker == fighter && text.Contains(FighterRisk.For(fighter).Chances.Resolve()), $"missing fighter odds in '{text}'");
                bool ok = days switch
                {
                    < 1 => text.Contains("under a day"),
                    1 => text.Contains("About 2 days away") && text.Contains("~1 day ") && !text.Contains("~1 days"),
                    _ => text.Contains($"{days * 2} days away") && text.Contains($"~{days} days to "),
                };
                DExpect("P1", ok && !text.Contains("cannot be judged"),
                    $"the hire plea does not carry the party's walk estimate ({eta} ticks, {days} day(s) each way): '{text}'");
            }
            finally
            {
                (VisitorPleas.TestAlways, VisitorPleas.StatPleas) = always;
                if (x.map.lordManager.lords.Contains(lord)) x.map.lordManager.RemoveLord(lord);
            }
        }

        /// <summary>The letter's honest away forms — unknown, under a day, singular, plural — found by reflection so a missing dispatch
        /// fails loudly.</summary>
        private static void MercenaryForms(DX x)
        {
            var seam = AccessTools.Method(typeof(VisitorPleas), "MercenaryText",
                new[] { typeof(int), typeof(NamedArgument), typeof(NamedArgument), typeof(NamedArgument), typeof(NamedArgument) });
            if (seam == null)
            {
                DExpect("P2", false, "the mercenary letter has no away-estimate dispatch (unknown / under a day / singular / plural)");
                return;
            }
            Pawn asker = DFresh(x, x.f);
            var fac = x.f.NameColored.Named("FACTION");
            var home = x.t.Label.Named("HOME");
            var silver = 500.Named("SILVER");
            var pa = asker.Named("PAWN");
            string Form(int away) => seam.Invoke(null, new object[] { away, fac, home, silver, pa }) as string ?? "";
            DExpect("P2", Form(-1).Contains("cannot be judged"), $"unknown still claims a number: '{Form(-1)}'");
            string shortText = Form(0);
            DExpect("P2", shortText.Contains("under a day") && !shortText.Contains("cannot be judged"),
                $"a walk under a day falls back to 'cannot be judged' although a number exists: '{shortText}'");
            string one = Form(1);
            DExpect("P2", one.Contains("~1 day ") && !one.Contains("~1 days"), $"one day is not singular: '{one}'");
            string many = Form(3);
            DExpect("P2", many.Contains("About 6 days away") && many.Contains("~3 days to "), $"plural days wrong: '{many}'");
            Log.Message($"[LivingWorld:test] pleaDays P2 forms checked against the dispatch");
        }
    }
}
