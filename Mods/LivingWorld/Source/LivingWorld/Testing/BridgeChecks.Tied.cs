using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing
{
    public static partial class BridgeChecks
    {
        /// <summary>The Reeve's added visits on the real colony, for the plans of ReeveChecks: a caravan and a group of visitors that the ties brought set out from the tied town, and the
        /// letter on arrival names it and why. The same request without the mark, or under another storyteller, belongs to no town.</summary>
        internal static void CheckTiedVisits(List<string> problems)
        {
            problems.Clear();
            Map map = Neighbourhood.Home ?? throw new InvalidOperationException("no colony for the tied visits");
            LivingWorldComponent comp = AidComp;
            // Right after a load the list of towns is empty until the first tick.
            if (comp.activeSettlements.Count == 0) comp.RebuildIndexes(seedMissing: false);
            float range = Neighbourhood.RadiusNoStore(map.Tile, Neighbours.Range);
            var towns = new List<Reeve.TownTerms>();
            Reeve.TryReach(comp, map.Tile, range, out List<CompSettlementLife> reach);
            // Half a month into the run the towns near by may all be cold to us, or the season wrong for their people: the nearest that can be made to send both is made a friend.
            int relations = arrRelations.Count;
            var seasons = new List<(FactionDef Def, FloatRange Allowed)>();
            CompSettlementLife tied = null;
            foreach (CompSettlementLife s in reach.OrderBy(s => Find.WorldGrid.ApproxDistanceInTiles(map.Tile, s.Settlement.Tile)))
            {
                Faction f = s.Settlement.Faction;
                if (f.def.permanentEnemy || !Bridge.CanSendVisitors(f) || !Find.WorldReachability.CanReach(s.Settlement.Tile, map.Tile)) continue;
                ArrSetRelation(f, Faction.OfPlayer, FactionRelationKind.Neutral, 60);
                seasons.Add((f.def, f.def.allowedArrivalTemperatureRange));
                f.def.allowedArrivalTemperatureRange = new FloatRange(-999f, 999f);
                Reeve.TryGather(comp, map.Tile, map, range, x => Roads.Connected(map, x), towns);
                if (towns.Any(t => t.Town == s && t.Trades))
                {
                    tied = s;
                    break;
                }
                PutBack();
            }

            void PutBack()
            {
                ArrUndoRelations(relations);
                for (int i = seasons.Count - 1; i >= 0; i--) seasons[i].Def.allowedArrivalTemperatureRange = seasons[i].Allowed;
                seasons.Clear();
            }
            if (tied == null)
            {
                problems.Add($"tied visits: none of the {reach.Count} towns in reach can be made to send both traders and visitors, nothing was checked");
                return;
            }
            var fames = towns.Select(s => (s.Town, s.Town.fame)).ToList();
            var pacts = comp.factionStates.Select(s => (State: s, s.tradePactUntil)).ToList();
            try
            {
                foreach (var (town, _) in fames) town.fame = town == tied ? 1f : 0f;
                foreach (var (state, _) in pacts) state.tradePactUntil = 0;
                foreach (IncidentDef def in new[] { IncidentDefOf.TraderCaravanArrival, IncidentDefOf.VisitorGroup }) Check(def);
            }
            finally
            {
                foreach (var (town, fame) in fames) town.fame = fame;
                foreach (var (state, until) in pacts) state.tradePactUntil = until;
                PutBack();
            }

            void Check(IncidentDef def)
            {
                void Expect(bool ok, string what) { if (!ok) problems.Add($"tied visits ({def.defName}): {what}"); }
                bool trade = def == IncidentDefOf.TraderCaravanArrival;
                var parms = new IncidentParms { target = map, points = 300f };
                Expect(Reeve.TiedTown(parms, map, trade, _ => true) == null, "a visit of Cassandra's own dates is given to a town");
                Reeve.MarkAdded(parms);
                Expect(Reeve.TiedTown(parms, map, trade, _ => false) == null, "a town that cannot send the group is chosen");
                if (!Reeve.OwnsCommerce(comp))
                {
                    Expect(Reeve.TiedTown(parms, map, trade, _ => true) == null, $"under {Find.Storyteller.def?.defName} a town is chosen");
                    return;
                }
                var mark = AidMark.Take(map, departedPawns: true);
                var stats = BridgeStats.Take();
                int visitors = Bridge.StatVisitors, visits = Bridge.StatVisitsArrived, lords = Bridge.StatVisitLords;
                var isolation = Isolation.Take(map, new[] { tied.Settlement.Faction });
                var before = (Find.TickManager.CurTimeSpeed, comp.IdHighWater, LivingWorldMod.Stored.figures);
                var ids = AccessTools.GetDeclaredFields(typeof(UniqueIDsManager)).Where(f => !f.IsStatic && f.FieldType == typeof(int)).ToArray();
                var oldIds = ids.Select(f => f.GetValue(Find.UniqueIDsManager)).ToArray();
                try
                {
                    LivingWorldMod.Stored.figures = false;
                    bool sent = (bool)AccessTools.Method(def.Worker.GetType(), "TryExecuteWorker").Invoke(def.Worker, new object[] { parms });
                    WorldParty party = WorldParty.All.SingleOrDefault(p => p.deferredParms == parms);
                    if (!sent || party == null)
                    {
                        problems.Add($"tied visits ({def.defName}): nobody set out (sent {sent})");
                        return;
                    }
                    Expect(party.originId == tied.Settlement.ID && party.Faction == tied.Settlement.Faction, $"it comes from {party.originName}, not from {tied.Settlement.Label}");
                    string line = Reeve.SentBecause(parms, party.originId, tied.Settlement.Label);
                    Expect(line != null && line.Contains("LW_Reeve_Sent_Name".Translate().Resolve()) && line.Contains(tied.Settlement.Label), $"the line does not name the town and the good name there: {line ?? "none"}");
                    Expect(Reeve.SentBecause(parms, -1, tied.Settlement.Label) == null, "a group from no town has a line too");
                    var seen = Find.LetterStack.LettersListForReading.ToHashSet();
                    bool came = Bridge.ExecuteDeferred(party, trade ? ContextKind.Trade : ContextKind.Visit);
                    StandardLetter letter = Find.LetterStack.LettersListForReading.OfType<StandardLetter>().LastOrDefault(l => !seen.Contains(l) && l.relatedFaction == tied.Settlement.Faction);
                    string text = letter?.Text.Resolve();
                    Expect(came && line != null && text?.EndsWith("\n\n" + line, StringComparison.Ordinal) == true, $"the letter does not end with the line (came {came}): {text ?? "no letter"}");
                    Log.Message($"[LivingWorld:test] tied visits: {def.defName}: {line}");
                }
                catch (Exception e) { problems.Add($"tied visits ({def.defName}): {e}"); }
                finally
                {
                    (Find.TickManager.CurTimeSpeed, LivingWorldMod.Stored.figures) = (before.CurTimeSpeed, before.figures);
                    mark.Cleanup(map);
                    if (isolation.Restore() is { } fault) problems.Add("tied visits isolation: " + fault);
                    AccessTools.FieldRefAccess<LivingWorldComponent, int>("nextId")(comp) = before.IdHighWater;
                    for (int i = 0; i < ids.Length; i++) ids[i].SetValue(Find.UniqueIDsManager, oldIds[i]);
                    (Bridge.StatVisitors, Bridge.StatVisitsArrived, Bridge.StatVisitLords) = (visitors, visits, lords);
                    CloseCounters(stats, problems, "tied visits");
                }
            }
        }
    }
}
