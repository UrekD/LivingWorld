using RimWorld;
using Verse;

namespace LivingWorld
{
    /// <summary>What kind of trader a group of merchants on its way to the colony is, for the texts about it. The kind is drawn with the incident,
    /// before the group sets out. A group without one (its kind's mod is gone) gets it at the door, so nobody can say yet.</summary>
    internal static class TraderKinds
    {
        internal static string Name(TraderKindDef kind) => kind?.label ?? "LW_Trader_NotKnownYet".Translate().Resolve();

        /// <summary>The kind at the start of the Chronicle's line about their way: "Bulk goods trader from ...".</summary>
        internal static string Head(TraderKindDef kind) => (kind?.label ?? "LW_Trader_Caravan".Translate().Resolve()).CapitalizeFirst();

        /// <summary>The inspect line; null for any other group.</summary>
        internal static string Line(WorldParty p) =>
            p.CarriesTraderIncident ? "LW_Trader_Kind".Translate(Name(p.deferredParms.traderKind).Named("KIND")).Resolve() : null;

        /// <summary>The group with its kind, for a row in a list.</summary>
        internal static string Group(WorldParty p)
        {
            if (!p.CarriesTraderIncident) return p.Label;
            TraderKindDef kind = p.deferredParms.traderKind;
            return (kind == null ? "LW_Trader_GroupNotKnownYet" : "LW_Trader_Group").Translate(p.Label.Named("GROUP"), Name(kind).Named("KIND")).Resolve();
        }

        /// <summary>A paragraph for a letter or a question: the kind, and for the game's own kinds what they usually bring. Empty for any other group.</summary>
        internal static string Paragraph(WorldParty p)
        {
            if (!p.CarriesTraderIncident) return "";
            TraderKindDef kind = p.deferredParms.traderKind;
            string text = "\n\n" + "LW_Trader_KindSentence".Translate(Name(kind).Named("KIND")).Resolve();
            return kind != null && (KnownKey + kind.defName).TryTranslate(out TaggedString known) ? text + " " + known.Resolve() : text;
        }

        internal const string KnownKey = "LW_TraderKnown_";
    }
}
