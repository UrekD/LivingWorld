using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace LivingWorld.Testing;

public static partial class DiplomacyChecks
{
    private static void RejectedPeace(LivingWorldComponent comp, Map map, Faction host, bool betrayal)
    {
        FactionState fs = comp.StateFor(host);
        var saved = (fs.traits, fs.rulerTraits, fs.treasury, fs.lastPlayerEnvoyTick, PlayerDiplomacy.TestOutcome);
        int goodwill = host.BaseGoodwillWith(Faction.OfPlayer);
        FactionRelationKind relation = host.PlayerRelationKind;
        WorldParty envoy = null;
        void Require(bool ok, string detail)
        {
            if (!ok) problems.Add($"peace refused by {host.Name} (betrayal {betrayal}): {detail}");
        }
        try
        {
            SidesChecks.ExactGoodwill(host, -100);
            fs.traits = new List<FactionTraitDef> { DefDatabase<FactionTraitDef>.AllDefsListForReading
                .First(t => betrayal ? t.treatyKeeping < 0.8f : t.treatyKeeping > 1f) };
            fs.rulerTraits = new List<RulerTraitDef>();
            fs.lastPlayerEnvoyTick = FactionState.Never;
            PlayerDiplomacy.TestOutcome = false;
            int balance = Demands.ColonySilver(map), answers = PlayerDiplomacy.StatPeaceAnswers;
            float treasury = fs.treasury;
            var letters = Find.LetterStack.LettersListForReading.ToHashSet();
            int deaths = comp.chronicle.entries.Count(e => e.def == LWChronicleDefOf.LW_PlayerEnvoyKilled && e.factionB == host.loadID);
            envoy = PlayerDiplomacy.Send(host, EnvoyMission.PlayerPeace, 200);
            Require(host.HostileTo(Faction.OfPlayer) && envoy != null && envoy.silver == 200
                && Demands.ColonySilver(map) == balance - 200, "expected a hostile host and a 200 silver dispatch");
            if (envoy == null) return;
            envoy.Tile = envoy.Destination.Tile;
            // TestOutcome forces refusal. The separate betrayal roll uses the first random draw.
            int seed = Enumerable.Range(1, 100).First(i =>
            {
                Rand.PushState(i);
                try { return Rand.Chance(0.35f); }
                finally { Rand.PopState(); }
            });
            Rand.PushState(seed);
            try { envoy.kind.Worker.ArrivedAtDestination(envoy); }
            finally { Rand.PopState(); }
            int kept = betrayal ? 200 : 100;
            string label = (betrayal ? "LW_Dipl_EnvoyKilledLabel" : "LW_Dipl_PeaceNoLabel").Translate(host.Name).Resolve();
            Require(Find.LetterStack.LettersListForReading.OfType<StandardLetter>().Count(l => !letters.Contains(l)
                && l.relatedFaction == host && l.Label.Resolve() == label && l.Text.Resolve().Contains(kept.ToString())) == 1, $"missing {label}");
            Require(host.HostileTo(Faction.OfPlayer) && fs.treasury == treasury + kept && Demands.ColonySilver(map) == balance - 200,
                $"treasury gained {fs.treasury - treasury}, expected {kept}");
            if (betrayal)
            {
                Require(envoy.Destroyed && !WorldParty.All.Contains(envoy) && PlayerDiplomacy.EnvoyTo(host) == null
                    && comp.chronicle.entries.Count(e => e.def == LWChronicleDefOf.LW_PlayerEnvoyKilled && e.factionB == host.loadID) == deaths + 1,
                    "murder not recorded or a party survived");
            }
            else
            {
                Require(envoy.phase == PartyPhase.Returning && envoy.silver == 100 && !envoy.Destroyed, "missing half-gift on the road");
                for (int tick = 0; tick < 5 * GenDate.TicksPerDay && !envoy.Destroyed; tick++) envoy.StepForTest();
                Require(envoy.Destroyed && envoy.Tile == map.Tile && Demands.ColonySilver(map) == balance - 100, "half the gift did not reach home");
            }
            Require(PlayerDiplomacy.StatPeaceAnswers == answers + 1 && envoy.silver == 0, "wrong answer count or unsettled gift");
        }
        finally
        {
            envoy?.Disband();
            (fs.traits, fs.rulerTraits, fs.treasury, fs.lastPlayerEnvoyTick, PlayerDiplomacy.TestOutcome) = saved;
            SidesChecks.ExactGoodwill(host, goodwill);
            host.RelationWith(Faction.OfPlayer).kind = Faction.OfPlayer.RelationWith(host).kind = relation;
        }
    }
}
