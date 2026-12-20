using System.Collections.Generic;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// The v3 icon set (one entry per approved candidate in .work/icons-v3/INVENTORY.md): commands, the overlay menu's leading glyphs, the
    /// movement legend's flight and caravan headers, and the queued feature icons. Every load is lazy and cached; a missing or failed
    /// texture resolves to <see cref="BaseContent.BadTex"/> instead of throwing, so a site never crashes a gizmo row - the Testing check
    /// IconsV3Checks is what fails when an icon that exists is not resolved here. Feature icons are exposed but wired nowhere yet: their
    /// features land in other lanes (intended sites are listed per property below).
    /// </summary>
    internal static class LWIcons
    {
        private static readonly Dictionary<string, Texture2D> Cache = new Dictionary<string, Texture2D>();

        private static Texture2D Get(string path)
        {
            if (Cache.TryGetValue(path, out Texture2D cached)) return cached;
            Texture2D tex = BaseContent.BadTex;
            try
            {
                tex = ContentFinder<Texture2D>.Get(path, reportFailure: true) ?? BaseContent.BadTex;
            }
            catch (System.Exception e)
            {
                Log.Warning($"LivingWorld: the icon at {path} could not be loaded: {e.Message}");
            }
            Cache[path] = tex;
            return tex;
        }

        // ---- Commands (Textures/LivingWorld/Commands/) ----
        /// <summary>Story/Abroad.cs gizmo (send an envoy abroad: teach, learn, peace).</summary>
        internal static Texture2D SendAbroad => Get("LivingWorld/Commands/SendAbroad");
        /// <summary>Story/HiredBands.cs gizmo (pay a faction to attack a town).</summary>
        internal static Texture2D HireBand => Get("LivingWorld/Commands/HireBand");
        /// <summary>Settlements/CompSettlementLife.cs town diplomacy button.</summary>
        internal static Texture2D Diplomacy => Get("LivingWorld/Commands/Diplomacy");
        /// <summary>UI/TributaryHistory.cs stewardship history button.</summary>
        internal static Texture2D Stewardship => Get("LivingWorld/Commands/Stewardship");
        /// <summary>Story/Tributaries.cs tribute rate button.</summary>
        internal static Texture2D TributeRate => Get("LivingWorld/Commands/TributeRate");
        /// <summary>Story/Tributaries.cs goods-requested button.</summary>
        internal static Texture2D TributeGoods => Get("LivingWorld/Commands/TributeGoods");
        /// <summary>Story/Tributaries.cs send-a-gift button.</summary>
        internal static Texture2D Gift => Get("LivingWorld/Commands/Gift");
        /// <summary>Story/Tributaries.cs release-town button (confirmation kept).</summary>
        internal static Texture2D ReleaseTown => Get("LivingWorld/Commands/ReleaseTown");
        /// <summary>People/KnownVoices.cs ask-a-visitor-about-home command.</summary>
        internal static Texture2D AskHome => Get("LivingWorld/Commands/AskHome");
        /// <summary>People/VisitorIntroductions.cs introduce-a-colonist command.</summary>
        internal static Texture2D Introduce => Get("LivingWorld/Commands/Introduce");
        /// <summary>People/PurchaseOrders.cs merchant order-goods gizmo.</summary>
        internal static Texture2D OrderGoods => Get("LivingWorld/Commands/OrderGoods");
        /// <summary>People/Commissions.cs sell-now command (via Economy/Handover.cs, per caller).</summary>
        internal static Texture2D SellNow => Get("LivingWorld/Commands/SellNow");
        /// <summary>Story/WarDead.cs return-the-war-dead command (via Economy/Handover.cs, per caller).</summary>
        internal static Texture2D ReturnBody => Get("LivingWorld/Commands/ReturnBody");
        /// <summary>UI/CourierOffers.cs retry-a-failed-collection command.</summary>
        internal static Texture2D RetryCollection => Get("LivingWorld/Commands/RetryCollection");
        /// <summary>Parties/WorldParty.cs bring-a-stranded-party's-passengers-home command.</summary>
        internal static Texture2D BringHome => Get("LivingWorld/Commands/BringHome");

        // ---- Overlay menu leading glyphs (Textures/LivingWorld/Overlay/) ----
        internal static Texture2D Off => Get("LivingWorld/Overlay/Off");
        internal static Texture2D WarFronts => Get("LivingWorld/Overlay/WarFronts");
        internal static Texture2D TradeRoutes => Get("LivingWorld/Overlay/TradeRoutes");
        internal static Texture2D Prosperity => Get("LivingWorld/Overlay/Prosperity");
        internal static Texture2D Shortage => Get("LivingWorld/Overlay/Shortage");
        internal static Texture2D Faiths => Get("LivingWorld/Overlay/Faiths");
        internal static Texture2D Movement => Get("LivingWorld/Overlay/Movement");
        /// <summary>The eighth row reuses the installed v2 borders glyph (UI/WorldOverlay.cs mode picker).</summary>
        internal static Texture2D Borders => Get("LivingWorld/UI/Borders");

        // ---- Movement legend headers (Textures/LivingWorld/Legend/) ----
        internal static Texture2D PlayerCaravan => Get("LivingWorld/Legend/PlayerCaravan");
        internal static Texture2D NpcCaravan => Get("LivingWorld/Legend/NpcCaravan");
        internal static Texture2D Pods => Get("LivingWorld/Legend/Pods");
        internal static Texture2D ImperialShuttle => Get("LivingWorld/Legend/ImperialShuttle");
        internal static Texture2D PassengerShuttle => Get("LivingWorld/Legend/PassengerShuttle");
        internal static Texture2D Gravship => Get("LivingWorld/Legend/Gravship");
        internal static Texture2D OtherFlight => Get("LivingWorld/Legend/OtherFlight");

        // ---- Queued feature icons (Textures/LivingWorld/Features/): installed and exposed, wired nowhere yet ----
        /// <summary>Intended: the overlay menu's map-detail parent entry (UI/WorldOverlay.cs, map-detail lane).</summary>
        internal static Texture2D MapDetail => Get("LivingWorld/Features/MapDetail");
        /// <summary>Intended: a draggable legend header handle (UI/OverlayLegend.cs, move/resize-legend lane).</summary>
        internal static Texture2D MoveLegend => Get("LivingWorld/Features/MoveLegend");
        /// <summary>Intended: a legend bottom-corner resize handle (UI/OverlayLegend.cs, move/resize-legend lane).</summary>
        internal static Texture2D ResizeLegend => Get("LivingWorld/Features/ResizeLegend");
        /// <summary>Intended: the comms desk market-day option (UI/CommsRegionalDesk.cs, market-day lane).</summary>
        internal static Texture2D MarketDay => Get("LivingWorld/Features/MarketDay");
        /// <summary>Intended: beside the trade-charters order choice (proto/charters, People/PurchaseOrders.cs area).</summary>
        internal static Texture2D Charter => Get("LivingWorld/Features/Charter");
        /// <summary>Intended: the war history's recorded-terms cue (UI/Page_Wars.History.cs, peace-terms lane).</summary>
        internal static Texture2D PeaceTerms => Get("LivingWorld/Features/PeaceTerms");
        /// <summary>Intended: a possible asylum decision row (proto/asylum, analogous People/VisitorPleas.cs).</summary>
        internal static Texture2D Asylum => Get("LivingWorld/Features/Asylum");
        /// <summary>Intended: the captive-exchange negotiation option (proto/kidnapped-slice0, UI/Dialog_Diplomacy.cs).</summary>
        internal static Texture2D Exchange => Get("LivingWorld/Features/Exchange");
        /// <summary>Intended: a recorded-pursuit warning cue (spec-pursuit, Parties/Interception.cs area).</summary>
        internal static Texture2D Pursuit => Get("LivingWorld/Features/Pursuit");
        /// <summary>Intended: the client-town patrol request (spec-tributary-stewardship, Story/Tributaries.cs area).</summary>
        internal static Texture2D Patrol => Get("LivingWorld/Features/Patrol");
        /// <summary>Intended: beside rebuilding deliveries (spec-tributary-stewardship, Settlements/CompSettlementLife.cs area).</summary>
        internal static Texture2D Rebuild => Get("LivingWorld/Features/Rebuild");
        /// <summary>Intended: the town healer's paid treatment (proto/inn-healer, Settlements/TownHealer.cs via Economy/Handover.cs).</summary>
        internal static Texture2D Healer => Get("LivingWorld/Features/Healer");
    }
}