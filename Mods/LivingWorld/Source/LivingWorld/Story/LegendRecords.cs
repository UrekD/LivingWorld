using System;
using System.Collections.Generic;
using RimWorld;
using Verse;

namespace LivingWorld
{
    public enum LegendKind : byte { Era, DarkAge, War, Dynasty, Rise, Fall, Ruin, Collapse, Founding, Relic }

    /// <summary>A milestone of the world's history, kept after the chronicle prunes its entries: typed fields only (names are
    /// snapshots, the year is the absolute in-game year, never a tick), text made when shown; <c>detail</c> is a short code.</summary>
    public class LegendRecord : IExposable
    {
        public int id;
        public int year;
        public byte day;
        public LegendKind kind;
        public int factionA = -1, factionB = -1;
        public int tile = -1;
        internal bool Silent => kind == LegendKind.Ruin && detail == nameof(FallCause.Silent);
        public string nameA, nameB, place, detail;
        /// <summary>The outgoing and incoming rulers of a new house (name snapshots; null: none known); only the dynasty
        /// detail shows them.</summary>
        public string outgoingRuler, incomingRuler;
        /// <summary>The <see cref="LegendRecord.id"/> of the record that led to this one (-1: none).</summary>
        public int causeId = -1;
        public int weight;

        /// <summary>Dates the record at this tick (longitude zero, as the whole record).</summary>
        internal void SetDate(long abs)
        {
            year = GenDate.Year(abs, 0f);
            day = (byte)Math.Max(0, Math.Min(255, GenDate.DayOfYear(abs, 0f)));
        }

        /// <summary>Moves a date a history wrote on its daily step: every day of it begins at <paramref name="dayTick"/> ticks into the day.</summary>
        internal void MoveDate(int dayTick, int shift) =>
            SetDate((year - 5500L) * GenDate.TicksPerYear + (long)day * GenDate.TicksPerDay + dayTick + shift);

        public void ExposeData()
        {
            Scribe_Values.Look(ref id, "id");
            Scribe_Values.Look(ref year, "year");
            Scribe_Values.Look(ref day, "day");
            Scribe_Values.Look(ref kind, "kind");
            Scribe_Values.Look(ref factionA, "fa", -1);
            Scribe_Values.Look(ref factionB, "fb", -1);
            Scribe_Values.Look(ref tile, "tile", -1);
            Scribe_Values.Look(ref nameA, "nameA");
            Scribe_Values.Look(ref nameB, "nameB");
            Scribe_Values.Look(ref place, "place");
            Scribe_Values.Look(ref detail, "detail");
            Scribe_Values.Look(ref causeId, "cause", -1);
            Scribe_Values.Look(ref outgoingRuler, "outRuler");
            Scribe_Values.Look(ref incomingRuler, "inRuler");
            Scribe_Values.Look(ref weight, "weight");
        }
    }

    /// <summary>Deep history's counters (only count: no RNG, nothing reads them to decide): the balance lines and the long
    /// plan's checks; a new world starts them over.</summary>
    public static class DeepTotals
    {
        /// <summary>Rulers who died of age (a deposed ruler with a fallen capital is not counted), rulers whose age was written at
        /// the landing, collapses, tech losses and gains, ages won back, restored peoples, era changes.</summary>
        public static int RulerDeaths, RulersAged, Collapses, TechLosses, TechGains, TechRegains, Restored, EraChanges;

        /// <summary>Tech losses and regains per century of the running history (index = year / 100, the last bucket holds
        /// the rest); the long plan asserts per century.</summary>
        public static readonly int[] CenturyLosses = new int[6], CenturyRegains = new int[6];

        /// <summary>Ages each faction (by id) lost in history and has not won back yet.</summary>
        private static readonly System.Collections.Generic.Dictionary<int, int> lostAges = new System.Collections.Generic.Dictionary<int, int>();

        private static int Century() => System.Math.Min(CenturyLosses.Length - 1, WorldHistory.RunYear / 100);

        public static void NoteLoss(int factionId)
        {
            TechLosses++;
            lostAges.TryGetValue(factionId, out int n);
            lostAges[factionId] = n + 1;
            if (SimClock.InHistory) CenturyLosses[Century()]++;
        }

        public static void NoteGain(int factionId)
        {
            TechGains++;
            if (!lostAges.TryGetValue(factionId, out int n) || n <= 0) return;
            lostAges[factionId] = n - 1;
            TechRegains++;
            if (SimClock.InHistory) CenturyRegains[Century()]++;
        }

        public static void ResetStatics()
        {
            RulerDeaths = RulersAged = Collapses = TechLosses = TechGains = TechRegains = Restored = EraChanges = 0;
            System.Array.Clear(CenturyLosses, 0, CenturyLosses.Length);
            System.Array.Clear(CenturyRegains, 0, CenturyRegains.Length);
            lostAges.Clear();
        }
    }

    /// <summary>The legend records: added beside the chronicle's milestones, culled by weight, shown by <see cref="Render"/>.</summary>
    public static class LegendRecords
    {
        public static int WeightOf(LegendKind kind) => kind switch
        {
            LegendKind.Fall => 100,
            LegendKind.Collapse => 80,
            LegendKind.Era => 60,
            LegendKind.Rise => 50,
            LegendKind.DarkAge => 40,
            LegendKind.War => 30,
            LegendKind.Dynasty => 20,
            LegendKind.Founding => 15,
            _ => 10,
        };

        public static int YearNow() => GenDate.Year(SimClock.TicksAbs, 0f);

        /// <summary>Adds a record dated now (null when the legend records are off: the inert test run); draws no RNG, and the
        /// public signature stays as compiled callers bind it, the ruling-house pair riding the AddRulers helper.</summary>
        public static LegendRecord Add(LivingWorldComponent comp, LegendKind kind, Faction a = null, Faction b = null, int tile = -1, string place = null,
            string detail = null, int causeId = -1, int weight = -1, string nameA = null, string nameB = null) =>
            AddRulers(comp, kind, a, b, tile, place, detail, causeId, weight, nameA, nameB, null, null);

        /// <summary>Add keeps the signature compiled callers bind; a Dynasty record's outgoing and incoming rulers ride here.</summary>
        public static LegendRecord AddRulers(LivingWorldComponent comp, LegendKind kind, Faction a = null, Faction b = null, int tile = -1, string place = null,
            string detail = null, int causeId = -1, int weight = -1, string nameA = null, string nameB = null, string outgoingRuler = null, string incomingRuler = null)
        {
            if (comp == null || Tuning.Inert) return null;
            var r = new LegendRecord
            {
                id = comp.nextLegendId++,
                kind = kind,
                factionA = a?.loadID ?? -1,
                factionB = b?.loadID ?? -1,
                tile = tile,
                nameA = nameA ?? a?.Name,
                nameB = nameB ?? b?.Name,
                place = place,
                detail = detail,
                causeId = causeId,
                outgoingRuler = outgoingRuler,
                incomingRuler = incomingRuler,
                weight = weight >= 0 ? weight : WeightOf(kind),
            };
            r.SetDate(SimClock.TicksAbs);
            comp.legends.Add(r);
            if (comp.legends.Count > Tuning.T.maxLegendRecords) Cull(comp.legends, Tuning.T.maxLegendRecords, comp.lw_ruinExpeditions, kind == LegendKind.Ruin ? r.id : -1);
            return r;
        }

        /// <summary>Brings the list down to 95% of the cap: records no other record names first, then the lowest weight, then
        /// the oldest, ties by id (a record a living record names stays while anything else can be dropped, and so does the one a ruin
        /// has its name from: without it the ruin cannot be explored).</summary>
        internal static void Cull(List<LegendRecord> legends, int cap, List<RuinExpedition> ruins = null, int newRuin = -1)
        {
            int target = Math.Max(1, cap - cap / 20);
            int drop = legends.Count - target;
            if (drop <= 0) return;
            var referenced = new HashSet<int>();
            foreach (LegendRecord r in legends)
                if (r.causeId >= 0) referenced.Add(r.causeId);
            // The new ruin is registered immediately after Add returns. Its identity and
            // those of existing sites must survive even when every other record is cited.
            var sites = new HashSet<int> { newRuin };
            if (ruins != null)
                foreach (RuinExpedition ruin in ruins)
                    if (ruin != null) sites.Add(ruin.legendId);
            var order = legends.FindAll(r => !sites.Contains(r.id));
            order.Sort((x, y) =>
            {
                int c = referenced.Contains(x.id).CompareTo(referenced.Contains(y.id));
                if (c == 0) c = x.weight.CompareTo(y.weight);
                if (c == 0) c = x.year.CompareTo(y.year);
                if (c == 0) c = x.day.CompareTo(y.day);
                return c != 0 ? c : x.id.CompareTo(y.id);
            });
            var gone = new HashSet<int>();
            for (int i = 0; i < drop && i < order.Count; i++) gone.Add(order[i].id);
            legends.RemoveAll(r => gone.Contains(r.id));
        }

        /// <summary>The id of the Fall record of a faction (-1: none kept).</summary>
        public static int FallOf(LivingWorldComponent comp, int factionId)
        {
            for (int i = comp.legends.Count - 1; i >= 0; i--)
                if (comp.legends[i].kind == LegendKind.Fall && comp.legends[i].factionA == factionId) return comp.legends[i].id;
            return -1;
        }

        /// <summary>A ruler name for a snapshot: blank and the "?" placeholder trim to null; at most 128 UTF-16 units,
        /// never cutting a surrogate pair.</summary>
        internal static string SnapName(string name)
        {
            if (string.IsNullOrWhiteSpace(name) || name == "?") return null;
            if (name.Length <= 128) return name;
            return name.Substring(0, char.IsHighSurrogate(name[127]) ? 127 : 128);
        }

        private static string Name(string name) => name.NullOrEmpty() ? "?" : name;

        private static string DetailCount(string detail, string code) => detail != null && detail.StartsWith(code + ":") ? detail.Substring(code.Length + 1) : "?";

        /// <summary>The record's text, from its typed fields and the def of its kind (never from Rand, never empty).</summary>
        public static string Render(LegendRecord r)
        {
            ChronicleEventDef def = DefDatabase<ChronicleEventDef>.GetNamedSilentFail("LW_Legend_" + r.kind) ?? LWChronicleDefOf.LW_Unknown;
            string a = Name(r.nameA), b = Name(r.nameB), detail = RenderDetail(r, a, b);
            string place = r.place.NullOrEmpty() ? "?" : r.place;
            if (r.kind == LegendKind.Rise) place = r.place.NullOrEmpty() ? "" : "LW_Legend_RiseAt".Translate(r.place).Resolve();
            if (r.Silent) return "LW_Silent_Legend".Translate(place.Named("TOWN"), a.Named("FACTION"), r.year.Named("YEAR")).Resolve();
            if (r.kind == LegendKind.Ruin && IsHome(r)) return HomeRuin(r, place, b);
            string text = def.text.Formatted(r.year.Named("YEAR"), a.Named("A"), b.Named("B"), place.Named("PLACE"), detail.Named("DETAIL")).Resolve();
            return text.NullOrEmpty() ? $"{r.kind} {r.year}" : text;
        }

        /// <summary>A ruin of the player's own home (Story/ColonyEnds.cs): told as a home, abandoned or razed.</summary>
        internal static bool IsHome(LegendRecord r) => r != null && r.factionA >= 0 && r.factionA == Faction.OfPlayerSilentFail?.loadID;

        internal static string HomeRuin(LegendRecord r, string place, string by) => r.detail == nameof(FallCause.Abandoned)
            ? "LW_Legend_HomeRuin_Abandoned".Translate(r.year.Named("YEAR"), place.Named("PLACE")).Resolve()
            : "LW_Legend_HomeRuin_Razed".Translate(r.year.Named("YEAR"), place.Named("PLACE"), by.Named("BY")).Resolve();

        internal static string RenderDetail(LegendRecord r, string a, string b)
        {
            string d = r.detail ?? "";
            switch (r.kind)
            {
                case LegendKind.Fall:
                    return ("LW_FallCause_" + (d.NullOrEmpty() ? "Conquered" : d)).Translate(b).Resolve();
                case LegendKind.War:
                    return d.StartsWith("towns:") ? "LW_Legend_WarTowns".Translate(DetailCount(d, "towns")).Resolve() : "LW_Legend_WarYears".Translate(DetailCount(d, "years")).Resolve();
                case LegendKind.Rise:
                    return d == "restored" ? "LW_Legend_RiseRestored".Translate(b).Resolve() : d == "arrival" ? "LW_Legend_RiseArrival".Translate().Resolve() : "LW_Legend_RiseFrom".Translate(b).Resolve();
                case LegendKind.Collapse:
                    return d.StartsWith("towns:") ? "LW_Collapse_Towns".Translate(DetailCount(d, "towns")).Resolve() : "LW_Collapse_Capital".Translate().Resolve();
                case LegendKind.DarkAge:
                    return "LW_Legend_DarkAgeFor".Translate(DetailCount(d, "years")).Resolve();
                case LegendKind.Era:
                    return (d == "dark" ? "LW_Era_Dark" : d == "golden" ? "LW_Era_Golden" : "LW_Era_Shift").Translate().Resolve() + (r.nameA.NullOrEmpty() ? "" : " (" + r.nameA + ")");
                default:
                    return d.NullOrEmpty() ? "?" : d;
            }
        }
    }
}
