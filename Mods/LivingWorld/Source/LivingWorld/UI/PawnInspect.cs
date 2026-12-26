using System.Collections.Generic;
using System.Text;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI.Group;

namespace LivingWorld
{
    /// <summary>What the world knows about a visitor in their inspect pane: the town they came from and the colony's name
    /// there; for recurring figures their history with the colony; for rulers their temperament and aim. On a colonist: the town they came from, the ruling houses they are tied to, or whose heir they are. On a prisoner: the town they were taken from.</summary>
    public static class PawnInspect
    {
        public static string ExtraLines(Pawn p)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp != null && p.Faction is { IsPlayer: true })
            {
                string guest = Wards.PawnLine(comp, p); // names the heir's town already
                string root = guest == null && Roots.Of(p) is PawnRoot r ? HomeLine(comp, r.settlementId, r.settlementName, r.factionId) : null;
                return Join(Join(guest, root), Oaths.PawnLines(comp, p));
            }
            string taken = comp != null && p.IsPrisonerOfColony && Prisoners.RecordOf(p) is PrisonerRecord held ? HomeLine(comp, held.homeId, held.homeName, held.factionId) : null;
            if (comp == null || p.Faction == null || !p.RaceProps.Humanlike || !p.Spawned || p.Map?.IsPlayerHome != true) return taken;
            var sb = new StringBuilder(taken);
            Settlement home = taken == null ? HomeOf(comp, p) : null;
            if (home != null)
            {
                CompSettlementLife life = home.GetComponent<CompSettlementLife>();
                string story = life == null ? null : StoryLabel(VisitorStories.StoryOf(comp, home));
                sb.Append("LW_Inspect_From".Translate(home.Label, home.Faction?.Name ?? "?"));
                if (story != null) sb.Append(" · ").Append(story);
                if (Fame.ShortLine(life) is string fame) sb.Append(" · ").Append(fame);
            }
            // The one line a visitor carries of a body the colony returned to their town (inspection only).
            if (VisitorStories.ReturnMention(comp, p, SimClock.TicksAbs) is string mention) sb.AppendLine().Append(mention);
            if (Figures.Of(p) is Figure f)
            {
                sb.AppendLine().Append("LW_Inspect_Figure".Translate(f.RoleLabel, f.visits));
                if (f.tradedSilver >= 1f) sb.Append(" · ").Append("LW_Inspect_Traded".Translate(Mathf.RoundToInt(f.tradedSilver)));
                if (f.FeudOpen) sb.AppendLine().Append("LW_Inspect_Sworn".Translate(f.nemesisName, f.avenges ?? "?"));
                string knows = KnownColonists(p.Map, f.friends);
                if (knows != null) sb.AppendLine().Append("LW_Inspect_Knows".Translate(knows));
                if (f.commissionDef != null)
                    sb.AppendLine().Append("LW_Inspect_Order".Translate(f.commissionCount, Commissions.LabelFor(f.commissionDef, f.commissionCount), Mathf.Max(0, f.commissionDue - Find.TickManager.TicksGame).ToStringTicksToPeriod(), f.commissionPrice));
                if (PurchaseOrders.InspectLine(f) is string purchase) sb.AppendLine().Append(purchase);
            }
            else if (p.Faction.leader == p && comp.ExistingStateFor(p.Faction) is FactionState fs && fs.rulerTraits.Count > 0)
            {
                sb.AppendLine().Append("LW_Inspect_Ruler".Translate(Rulers.TraitsLabel(fs), Rulers.GoalLabel(comp, fs)));
                string knows = KnownColonists(p.Map, fs.rulerFriends);
                if (knows != null) sb.AppendLine().Append("LW_Inspect_Knows".Translate(knows));
            }
            return sb.Length == 0 ? null : sb.ToString();
        }

        /// <summary>The town the pawn's group came from (its incident context), else a figure's home.</summary>
        private static Settlement HomeOf(LivingWorldComponent comp, Pawn p)
        {
            Lord lord = p.GetLord();
            if (lord != null)
                foreach (IncidentContext ctx in comp.contexts)
                    if (ctx.lordId == lord.loadID && LivingWorldComponent.WorldObjectById(ctx.originId) is Settlement s) return s;
            return Figures.Of(p) is Figure f ? LivingWorldComponent.WorldObjectById(f.homeId) as Settlement : null;
        }

        private static string Join(string a, string b) => a == null ? b : b == null ? a : a + "\n" + b;

        /// <summary>"From Silverbrook (Delthaquaus)" for a recorded home, and what matters there today: it is gone, others hold it, it is sick.</summary>
        private static string HomeLine(LivingWorldComponent comp, int townId, string townName, int peopleId)
        {
            var town = LivingWorldComponent.WorldObjectById(townId) as Settlement;
            string name = town?.Label ?? townName;
            if (name.NullOrEmpty() || name == "?") return null; // nobody wrote it down
            Faction people = comp.FactionById(peopleId);
            var sb = new StringBuilder("LW_Inspect_From".Translate(name, people?.Name ?? "?").Resolve());
            if (town == null) return sb.Append(" · ").Append("LW_Inspect_Home_Fallen".Translate().Resolve()).ToString();
            if (people != null && town.Faction != null && town.Faction != people) sb.Append(" · ").Append("LW_Inspect_Home_Held".Translate(town.Faction.Name).Resolve());
            if (PlagueAt(comp, town)) sb.Append(" · ").Append("LW_Inspect_Home_Plague".Translate().Resolve());
            else if (Sickness.Sick(town.GetComponent<CompSettlementLife>())) sb.Append(" · ").Append(StoryLabel(HomeStory.Sick));
            else if (DrugTrade.Epidemic(town.GetComponent<CompSettlementLife>())) sb.Append(" · ").Append(StoryLabel(HomeStory.Hooked));
            return sb.ToString();
        }

        /// <summary>A plague struck the town in the last fortnight, as long as visitors speak of a sack.</summary>
        private static bool PlagueAt(LivingWorldComponent comp, Settlement town)
        {
            for (int i = comp.chronicle.entries.Count - 1; i >= 0; i--)
            {
                ChronicleEntry e = comp.chronicle.entries[i];
                if ((long)SimClock.TicksAbs - e.ticksAbs > GenDate.TicksPerDay * 15) return false;
                if (e.worldObjectId == town.ID && e.def == LWChronicleDefOf.LW_Plague) return true;
            }
            return false;
        }

        private static string StoryLabel(HomeStory story) => story == HomeStory.None ? null : ("LW_Inspect_Story_" + story).Translate().Resolve();

        private static string KnownColonists(Map map, List<int> ids)
        {
            if (ids.NullOrEmpty() || map == null) return null;
            var names = new List<string>();
            foreach (Pawn c in map.mapPawns.FreeColonists)
                if (ids.Contains(c.thingIDNumber)) names.Add(c.LabelShort);
            return names.Count == 0 ? null : string.Join(", ", names);
        }
    }

    [HarmonyPatch(typeof(Pawn), nameof(Pawn.GetInspectString))]
    public static class Patch_Pawn_GetInspectString
    {
        public static void Postfix(Pawn __instance, ref string __result)
        {
            string extra;
            try
            {
                extra = PawnInspect.ExtraLines(__instance);
            }
            catch (System.Exception e)
            {
                LWLog.ErrorOnce("pawn inspect: " + e, 0x4c57_1001);
                return;
            }
            if (extra.NullOrEmpty()) return;
            __result = __result.NullOrEmpty() ? extra : __result.TrimEnd() + "\n" + extra;
        }
    }
}
