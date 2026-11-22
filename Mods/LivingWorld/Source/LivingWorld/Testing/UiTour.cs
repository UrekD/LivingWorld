using HarmonyLib;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using RimWorld.QuestGen;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>
    /// Plan "uitour" (windowed runs): steps through the mod's UI on a real-time timer and logs
    /// "[LivingWorld:ui] step N name" so tools/uitour.sh can screenshot each step. Quits at the end.
    /// </summary>
    public static class UiTour
    {
        private const float StepSeconds = 25f;
        private static int step = -1;
        private static float nextAt;
        private static readonly List<(string name, System.Action action)> steps = new List<(string, System.Action)>();
        private const int TownMaxLinks = 8;
        private const int BareLinks = 5;
        private const float TradeShotTiles = 12f;
        private static Caravan roadCaravan;
        /// <summary>The road contract step's rig: what the step made the world (a blocked pair, an open offer) until the next step takes it back.</summary>
        private static RoadChecks.ContractRig tourContract;
        private static readonly List<(int a, int b, RoadDef was)> roadLinks = new List<(int, int, RoadDef)>();
        // The hold steps: the assault map and town the dialog is for, what the tour put on the world (speed, the town's old masters' relation with the colony, a made-up war) and takes back.
        private static TributaryChecks.Assault holdAssault;
        private static Settlement holdTown;
        private static TimeSpeed holdSpeed;
        private static (int factionId, FactionRelationKind kind, int goodwill)? holdRelation;
        private static War holdWar;
        // The arms step: the town and the supply it held before the tour made one up (put back by CleanUpArms).
        private static (CompSettlementLife town, float supplied, int factionId)? armsShot;
        /// <summary>Runs on the frame after the step that set it (the inspect pane takes a selection a frame later, and only then keeps the tab it is told to open).</summary>
        private static System.Action nextFrame;
        // The friends-inside step: the made-up freed captive (figure and pawn) and the letter it sent, which the next step takes back.
        private static Figure friendsFigure;
        private static Pawn friendsPawn;
        private static Letter friendsLetter;
        // The siege step: the caravan beside the camp, and what the step made the world (a band of its own sent from FROM, the besieged town's food before the camp), put back by CleanUpSiege.
        private const float SiegeStrength = 200f;
        private static Caravan siegeCaravan;
        private static WorldParty siegeBand;
        private static CompSettlementLife siegeFrom;
        private static (CompSettlementLife town, float food)? siegeFood;
        private static Settlement siegeTown;
        // The aid and request-trader steps' rigs (what they made of the world is put back by CleanUpAid).
        private static BridgeChecks.AidRig aidRig, traderRig;
        // The purchase, commission and open-matters steps' visiting merchants with the market and relations they changed; the hostage step's captive; the matters step's made-up records.
        private static TourVisit purchase, commission, mattersOrder;
        private static Pawn hostagePawn;
        private static Figure hostageFigure;
        private static ChoiceLetter_Ransom hostageLetter;
        private static (FactionState fs, float treasury)? hostageTreasury;
        private static AidRequest mattersAid;
        private static WarRequest mattersWar;
        private static int mattersSeeded;
        private static TimeSpeed? mattersSpeed;
        // The trade request step's quest, the letters before it, and the undo of what it made of the market and the other towns' requests.
        private static Quest requestQuest;
        private static HashSet<Letter> requestLetters;
        private static readonly List<System.Action> requestUndo = new List<System.Action>();

        public static void Update()
        {
            if (steps.Count == 0) Build();
            if (nextFrame != null)
            {
                System.Action pending = nextFrame;
                nextFrame = null;
                pending();
            }
            if (Time.realtimeSinceStartup < nextAt) return;
            step++;
            if (step >= steps.Count)
            {
                CleanUpRoads();
                CleanUpRoadContract();
                CleanUpTownShots();
                CleanUpFriends();
                CleanUpHold();
                CleanUpArms();
                CleanUpSiege();
                CleanUpOrderSteps();
                Log.Message("[LivingWorld:ui] done");
                Log.Message($"[LivingWorld:test] {(AutoTest.ErrorCount == 0 ? "PASS" : "FAIL")} plan=uitour errors={AutoTest.ErrorCount} {string.Join(" | ", AutoTest.FirstErrors)}");
                Root.Shutdown();
                return;
            }
            try
            {
                steps[step].action();
                Log.Message($"[LivingWorld:ui] step {step} {steps[step].name}");
            }
            catch (System.Exception e)
            {
                Log.Error($"[LivingWorld] ui tour step {steps[step].name} failed: {e}");
            }
            nextAt = Time.realtimeSinceStartup + StepSeconds;
        }

        private static bool seededEnvoy, seededFeud;

        /// <summary>
        /// What the Region page's open matters made over the frames it was open: the rows (and their kinds) and how many times they were built (the first draw builds them, no draw
        /// after it builds them again unless the hour changed). The envoy and the feud the tour seeds are matters: with either seeded there must be a row.
        /// </summary>
        private static void LogOpenMatters()
        {
            Page_Region page = Find.WindowStack.WindowOfType<MainTabWindow_Chronicle>() is { } w ? Traverse.Create(w).Field("pages").GetValue<List<ChroniclePage>>()?.OfType<Page_Region>().FirstOrDefault() : null;
            if (page == null)
            {
                Log.Error("[LivingWorld:ui] open matters: the Region page was not found");
                return;
            }
            string kinds = string.Join(", ", page.matters.Select(m => m.kind).GroupBy(k => k).Select(g => $"{g.Key} {g.Count()}"));
            Log.Message($"[LivingWorld:ui] open matters: {page.matters.Count} ({(kinds.Length == 0 ? "none" : kinds)}) builds {page.mattersBuilds}; seeded: envoy {seededEnvoy}, feud {seededFeud}");
            if ((seededEnvoy || seededFeud) && page.matters.Count == 0) Log.Error("[LivingWorld:ui] open matters: an envoy or a feud was seeded but the page lists nothing");
            if (page.matters.Count < mattersSeeded) Log.Error($"[LivingWorld:ui] open matters: {mattersSeeded} records were made up for the page but it lists {page.matters.Count} rows");
            if (page.mattersBuilds < 1 || page.mattersBuilds > 2) Log.Error($"[LivingWorld:ui] open matters: {page.mattersBuilds} builds over the frames the page was open, expected 1 or 2");
        }

        private static void Build()
        {
            MainButtonDef chronicle = DefDatabase<MainButtonDef>.GetNamed("LW_Chronicle");
            steps.Add(("map", () =>
            {
                Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
                // An envoy on its way, so the Factions page shows one.
                Faction foe = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(f => PlayerDiplomacy.CannotSend(f) == null && f.HostileTo(Faction.OfPlayer));
                WorldParty envoy = foe == null ? null : PlayerDiplomacy.Send(foe, EnvoyMission.PlayerPeace);
                Log.Message($"[LivingWorld:ui] envoy to {foe?.Name ?? "nobody"}: {(envoy != null ? PlayerDiplomacy.EnvoyStatus(envoy) : "not sent")}");
                seededEnvoy = envoy != null;
                // Followed, so the Region page has a row (and the factions page a lit pin).
                if (foe != null && !Follows.Is(FollowKind.Faction, foe.loadID)) Follows.Toggle(FollowKind.Faction, foe.loadID, foe.Name);
                // A blood feud with the faction the diplomacy dialog will show (People, Legends and the blood price offer).
                Faction feudFaction = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(x => PlayerDiplomacy.CannotSend(x) == null && x.HostileTo(Faction.OfPlayer));
                Settlement town = feudFaction == null ? null : Find.WorldObjects.Settlements.FirstOrDefault(x => x.Faction == feudFaction);
                Pawn slayer = Find.CurrentMap?.mapPawns.FreeColonistsSpawned.FirstOrDefault();
                if (town != null && slayer != null)
                {
                    Pawn warlord = PawnGenerator.GeneratePawn(new PawnGenerationRequest(feudFaction.RandomPawnKind(), feudFaction, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true,
                        fixedBiologicalAge: 50f, fixedChronologicalAge: 50f));
                    Find.WorldPawns.PassToWorld(warlord);
                    Figures.FindFor(town.ID, FigureRole.Warlord)?.pawn?.Kill(null);
                    Figures.Register(warlord, FigureRole.Warlord, town);
                    warlord.Kill(new DamageInfo(DamageDefOf.Cut, 500f, instigator: slayer));
                    Log.Message($"[LivingWorld:ui] feud with {feudFaction.Name}: {Feuds.HasOpenFeud(feudFaction)}");
                    seededFeud = Feuds.HasOpenFeud(feudFaction);
                }
            }));
            string[] pages = { "news", "region", "factions", "relations", "wars", "settlements", "markets", "people", "legends" };
            for (int i = 0; i < pages.Length; i++)
            {
                int index = i;
                steps.Add(("chronicle-" + pages[i], () =>
                {
                    // The Markets page is left on its prices view again, and what the routes view did is logged.
                    if (pages[index] == "people") Log.Message($"[LivingWorld:ui] {TradePlanner.MetricsLine()}");
                    if (pages[index] == "factions") LogOpenMatters(); // the step after the Region page: it was drawn for a whole step
                    Page_Markets.View = Page_Markets.MarketsView.Prices;
                    Find.MainTabsRoot.SetCurrentTab(chronicle, playSound: false);
                    Find.WindowStack.WindowOfType<MainTabWindow_Chronicle>()?.SelectPage(index);
                }));
                if (pages[i] != "markets") continue;
                steps.Add(("markets-routes", () =>
                {
                    Page_Markets.View = Page_Markets.MarketsView.Routes;
                    Find.MainTabsRoot.SetCurrentTab(chronicle, playSound: false);
                    Find.WindowStack.WindowOfType<MainTabWindow_Chronicle>()?.SelectPage(index);
                }));
            }
            steps.Add(("diplomacy-dialog", () =>
            {
                Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
                Faction f = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(x => PlayerDiplomacy.CannotSend(x) == null && x.HostileTo(Faction.OfPlayer))
                            ?? Find.FactionManager.AllFactionsListForReading.FirstOrDefault(x => PlayerDiplomacy.CannotSend(x) == null);
                if (f != null) Find.WindowStack.Add(new Dialog_Diplomacy(f));
            }));
            steps.Add(("world-warband", () =>
            {
                Find.WindowStack.TryRemove(typeof(Dialog_Diplomacy), doCloseSound: false);
                Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
                Find.WorldSelector.ClearSelection();
                // The world view framed on the band, nothing selected (the next step selects it).
                WorldParty p = TourBand();
                if (p != null) CameraJumper.TryJump(p);
                else CameraJumper.TryShowWorld();
            }));
            steps.Add(("world-warband-select", () =>
            {
                Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
                WorldParty p = TourBand();
                if (p != null) CameraJumper.TryJumpAndSelect(p);
                else CameraJumper.TryShowWorld();
            }));
            steps.Add(("world-siege", SiegeShot));
            steps.Add(("world-siege-tab", () =>
            {
                // The besieged town's tab, with its siege line (the camp of the step before is still there).
                if (siegeTown == null) return;
                Find.WorldSelector.ClearSelection();
                CameraJumper.TryShowWorld();
                CameraJumper.TryJumpAndSelect(siegeTown);
                nextFrame = () => Find.World.UI.inspectPane.OpenTabType = typeof(WITab_SettlementLife);
                Log.Message($"[LivingWorld:ui] siege tab: {siegeTown.LabelCap}: {Sieges.TownLine(siegeTown.GetComponent<CompSettlementLife>()) ?? "no siege line"}");
                if (Sieges.TownLine(siegeTown.GetComponent<CompSettlementLife>()) == null) Log.Error($"[LivingWorld] ui tour: the tab of the besieged {siegeTown.LabelCap} has no siege line");
            }));
            steps.Add(("world-settlement", () =>
            {
                CleanUpSiege();
                Find.WorldSelector.ClearSelection();
                Map home = Find.AnyPlayerHomeMap;
                // The avenger's town (its tab shows the oath), else the nearest town.
                Figure avenger = LivingWorldComponent.Instance.figures.FirstOrDefault(x => x.FeudOpen && x.Alive);
                Settlement s = (avenger == null ? null : LivingWorldComponent.WorldObjectById(avenger.homeId) as Settlement)
                    ?? LivingWorldComponent.Instance.activeSettlements.Select(c => c.Settlement)
                    .OrderBy(x => home == null ? 0f : Find.WorldGrid.ApproxDistanceInTiles(home.Tile, x.Tile)).FirstOrDefault();
                if (s != null) CameraJumper.TryJumpAndSelect(s);
            }));
            steps.Add(("world-settlement-tab", () =>
            {
                WorldObject sel = Find.WorldSelector.SingleSelectedObject;
                if (sel != null) Find.World.UI.inspectPane.OpenTabType = typeof(WITab_SettlementLife);
            }));
            steps.Add(("world-settlement-peoples", PeoplesShot));
            steps.Add(("world-friends-inside", FriendsInsideShot));
            steps.Add(("arms-tab", ArmsTab));
            steps.Add(("world-overview", () =>
            {
                CleanUpFriends();
                CleanUpArms();
                Find.WorldSelector.ClearSelection();
                CameraJumper.TryShowWorld();
            }));
            steps.Add(("world-borders", () =>
            {
                // The overlay on, centred on the colony and its neighbours.
                WorldOverlay.SetMode(WorldOverlayMode.Borders);
                Find.WorldSelector.ClearSelection();
                Map home = Find.AnyPlayerHomeMap;
                if (home != null) CameraJumper.TryJump(home.Tile);
                Log.Message($"[LivingWorld:ui] {Territory.Summary()}");
            }));
            steps.Add(("world-overlay-prosperity", () => OverlayShot(WorldOverlayMode.Prosperity, null)));
            steps.Add(("world-overlay-shortage", () => OverlayShot(WorldOverlayMode.Shortage, LWDefOf.LW_Food)));
            steps.Add(("world-overlay-war", () => OverlayShot(WorldOverlayMode.WarFronts, null)));
            steps.Add(("world-overlay-trade", () => OverlayShot(WorldOverlayMode.Trade, null)));
            steps.Add(("world-overlay-faiths", () =>
            {
                if (!Dlc.Faiths)
                {
                    Log.Message("[LivingWorld:ui] faith overlay: the faith part is off (no Ideology, classic mode or switched off), step skipped");
                    return;
                }
                OverlayShot(WorldOverlayMode.Faiths, null);
            }));
            steps.Add(("world-overlay-menu", () =>
            {
                // The button's menu over the trade routes map (the second menu, for the good, is the same list with a check mark on food).
                Find.WindowStack.Add(new FloatMenu(WorldOverlay.MenuOptions()));
                Log.Message($"[LivingWorld:ui] overlay menu: {string.Join(" | ", WorldOverlay.MenuEntries().Select(e => e.label + (e.ticked ? " [current]" : "")))}; shortage menu has {WorldOverlay.ShortageMenuEntries().Count} entries");
            }));
            steps.Add(("settings", () =>
            {
                Find.WindowStack.TryRemove(typeof(FloatMenu), doCloseSound: false);
                WorldOverlay.SetMode(WorldOverlayMode.Borders); // the overlay is left as it was before the heatmap and war steps
                CameraJumper.TryHideWorld();
                Mod mod = LoadedModManager.GetMod<LivingWorldMod>();
                Find.WindowStack.Add(new Dialog_ModSettings(mod));
            }));
            steps.Add(("world-road-gizmo", () =>
            {
                Find.WindowStack.TryRemove(typeof(Dialog_ModSettings), doCloseSound: false);
                Map home = Neighbourhood.Home;
                PlanetLayer surface = Roads.Surface();
                if (!Roads.Active || home == null || Roads.SurfaceId(surface, home.Tile) < 0)
                {
                    Log.Message("[LivingWorld:ui] roads: off or no colony on the surface, road steps skipped");
                    return;
                }
                // Colonists next to the colony, as the road tests form them, with stone blocks for the stone tier.
                var around = new List<PlanetTile>();
                surface.GetTileNeighbors(home.Tile, around);
                PlanetTile at = PlanetTile.Invalid;
                foreach (PlanetTile n in around)
                    if (Roads.Buildable(surface, n.tileId, home.Tile.tileId) && !Find.WorldObjects.AnyWorldObjectAt(n))
                    {
                        at = n;
                        break;
                    }
                var pawns = new List<Pawn>();
                for (int i = 0; at.Valid && i < 3; i++)
                {
                    Pawn p = RoadChecks.TempColonist();
                    if (p != null) pawns.Add(p);
                }
                if (pawns.Count == 0)
                {
                    Log.Message("[LivingWorld:ui] roads: no free tile beside the colony or no colonist to send, gizmo step skipped");
                    return;
                }
                GiveBlocksForLinks(pawns, 2);
                roadCaravan = RoadChecks.MakeCaravan(at, pawns.ToArray());
                CameraJumper.TryJumpAndSelect(roadCaravan);
                // The build gizmo is only offered while the caravan is the single selection; its click opens the tier menu.
                Command_Action build = roadCaravan.GetComponent<CompRoadBuilder>()?.GetGizmos().OfType<Command_Action>().FirstOrDefault();
                build?.action();
                Log.Message($"[LivingWorld:ui] road gizmo: {(build == null ? "missing" : build.Disabled ? build.disabledReason : "ready")} (blocks {CompRoadBuilder.StoneBlocksOwned(roadCaravan)}, mass {roadCaravan.MassUsage:F0}/{roadCaravan.MassCapacity:F0})");
            }));
            steps.Add(("world-road-built", () =>
            {
                Find.WindowStack.TryRemove(typeof(FloatMenu), doCloseSound: false);
                Find.WorldSelector.ClearSelection();
                RoadChecks.DisposeCaravan(roadCaravan);
                roadCaravan = null;
                Map home = Neighbourhood.Home;
                PlanetLayer surface = Roads.Surface();
                if (!Roads.Active || home == null || Roads.SurfaceId(surface, home.Tile) < 0) return;
                List<int> route = RoadSite(surface, home, out Settlement town);
                if (route.Count < 3)
                {
                    Log.Message("[LivingWorld:ui] roads: no bare land beside the colony, built-road step skipped");
                    return;
                }
                for (int i = 0; i + 1 < route.Count; i++)
                {
                    RoadDef was = Roads.RoadBetween(route[i], route[i + 1]);
                    if (Roads.LaySegment(route[i], route[i + 1], LWRoadDefOf.StoneRoad, player: true) == LayResult.Changed) roadLinks.Add((route[i], route[i + 1], was));
                }
                Roads.FlushRedraw();
                CameraJumper.TryShowWorld();
                CameraJumper.TryJump(new PlanetTile(route[route.Count / 2], surface));
                // The joined town's inspect pane carries the "Joined to <colony> by road" line.
                if (town != null) Find.WorldSelector.Select(town, playSound: false);
                Log.Message($"[LivingWorld:ui] roads layer dirty after the flush: {surface.GetLayer<WorldDrawLayer_Roads>()?.Dirty.ToString() ?? "no layer"}");
                Log.Message($"[LivingWorld:ui] road of {route.Count - 1} links ({roadLinks.Count} laid), town {town?.Label ?? "none"}: {(town == null ? "-" : Roads.InspectLine(town) ?? "not joined")}");
            }));
            steps.Add(("world-road-contract", RoadContractShot));
            // What the merchants and the comms console show a player (each step puts back what the one before made, the last one at the start of town-healthy).
            steps.Add(("aid-call", AidCall));
            steps.Add(("aid-refused", AidRefused));
            steps.Add(("request-trader", RequestTrader));
            steps.Add(("purchase-order", PurchaseMenu));
            steps.Add(("purchase-confirm", PurchaseConfirm));
            steps.Add(("commission-handover", CommissionHandover));
            steps.Add(("trade-request-quest", TradeRequestQuest));
            steps.Add(("hostage-letter", HostageLetter));
            steps.Add(("open-matters", () => OpenMatters(chronicle)));
            // The nearest town's map as an attack would find it: healthy stores, then sacked and starving. Each map goes at the next step (and at the end).
            steps.Add(("town-healthy", () =>
            {
                LogOpenMatters(); // the Region page of the step before: it was drawn for a whole step with the made-up matters
                Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
                CleanUpOrderSteps();
                CleanUpRoadContract();
                Find.WindowStack.TryRemove(typeof(FloatMenu), doCloseSound: false);
                Find.WorldSelector.ClearSelection();
                TownShots.Show(sacked: false);
            }));
            steps.Add(("town-sacked", () => TownShots.Show(sacked: true)));
            // Last: holding a town changes the world for good (a new faction, a war), so no step comes after these two.
            steps.Add(("hold-dialog", HoldDialog));
            steps.Add(("tributary-tab", TributaryTab));
        }

        /// <summary>
        /// The hold choice as a player meets it: a town of a faction at odds with the colony is attacked the way the assault tests do (its map, the defenders gone, one
        /// colonist of ours on it), and the real defeat check opens the real dialog (no test answer) over the assault map. Time stands still while it is open.
        /// </summary>
        private static void HoldDialog()
        {
            TownShots.Clear();
            CleanUpHold();
            Find.WindowStack.TryRemove(typeof(FloatMenu), doCloseSound: false);
            Find.WorldSelector.ClearSelection();
            CameraJumper.TryHideWorld();
            Map home = Find.AnyPlayerHomeMap;
            CompSettlementLife pick = HoldTarget(home);
            if (pick == null)
            {
                Log.Message("[LivingWorld:ui] hold dialog: no town the colony could hold (needs a faction with another town, no quest, room under the cap), steps skipped");
                return;
            }
            Settlement s = pick.Settlement;
            Faction owner = s.Faction;
            FactionRelation relation = owner.RelationWith(Faction.OfPlayer);
            holdRelation = (owner.loadID, relation.kind, relation.baseGoodwill);
            holdSpeed = Find.TickManager.CurTimeSpeed;
            holdTown = s;
            holdAssault = TributaryChecks.Attack(s);
            Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
            Tributaries.TestChoice = null;
            Current.Game.CurrentMap = holdAssault.map; // the player meets the dialog looking at the assault map (removed with the assault, by the next step or CleanUpHold)
            SettlementDefeatUtility.CheckDefeated(s);
            bool open = Find.WindowStack.WindowOfType<Dialog_NodeTree>() != null;
            string cannot = Tributaries.CannotHold(s);
            Log.Message($"[LivingWorld:ui] hold dialog: {s.LabelCap} of {owner.Name}, dialog open {open}, hold option {(cannot == null ? "enabled" : "disabled (" + cannot + ")")}");
            if (!open) Log.Error($"[LivingWorld] ui tour: the hold dialog did not open for {s.LabelCap}");
        }

        /// <summary>A marching war band out in the open reads best; one sitting in a town hides under its icon.</summary>
        private static WorldParty TourBand() =>
            WorldParty.All.FirstOrDefault(x => x.kind == LWPartyDefOf.LW_WarBand && Marching(x) && TilesToNearestSettlement(x) >= 3f)
            ?? WorldParty.All.FirstOrDefault(x => x.kind == LWPartyDefOf.LW_WarBand) ?? WorldParty.All.FirstOrDefault();

        /// <summary>
        /// The colony presses Hold (the node is built again, as the dialog's was, and its first option runs), its people walk out, the transfer runs, and a war with a
        /// faction the colony is not at odds with is answered by standing aside (so the tab has the A5 line). The world view opens on the town with its tab.
        /// </summary>
        private static void TributaryTab()
        {
            Find.WindowStack.TryRemove(typeof(Dialog_NodeTree), doCloseSound: false);
            Settlement s = holdTown;
            if (s == null || holdAssault == null)
            {
                Log.Message("[LivingWorld:ui] tributary tab: no town was offered, step skipped");
                return;
            }
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            DiaOption hold = Tributaries.BuildHoldNode(s).options[(int)HoldChoice.Hold];
            if (hold.disabled) Log.Error($"[LivingWorld] ui tour: the hold option is disabled: {hold.disabledReason}");
            else hold.action();
            TributaryChecks.Leave(holdAssault);
            holdAssault = null;
            TributaryRecord r = Tributaries.RecordFor(s.ID);
            for (int i = 0; r != null && i < 6 && r.state == TributaryState.Yielded; i++) Tributaries.Tick(comp, r);
            Find.TickManager.CurTimeSpeed = holdSpeed;
            if (r == null || r.state != TributaryState.Held)
            {
                Log.Error($"[LivingWorld] ui tour: the town is {(r == null ? "not held (no record)" : r.state.ToString())} after the transfer");
                return;
            }
            AnswerWar(comp, r);
            Messages.Clear(); // the war's "stood aside" line would hang over the tab in the shot
            Find.WorldSelector.ClearSelection();
            CameraJumper.TryShowWorld();
            CameraJumper.TryJumpAndSelect(s);
            nextFrame = () => Find.World.UI.inspectPane.OpenTabType = typeof(WITab_SettlementLife);
            Log.Message($"[LivingWorld:ui] tributary tab: {s.LabelCap} held by {comp.FactionById(r.clientFactionId)?.Name}, abandoned until {(r.abandonedUntilTick > SimClock.Now ? "day +" + ((r.abandonedUntilTick - SimClock.Now) / GenDate.TicksPerDay) : "never (no war letter)")}, " +
                        $"tab line: {(Tributaries.InspectLine(s) ?? "none")}");
        }

        /// <summary>A war between the held town's client and a faction the colony is at peace with, as the game would tell it: the letter comes, and the colony stands aside. The made-up war ends at once.</summary>
        private static void AnswerWar(LivingWorldComponent comp, TributaryRecord r)
        {
            Faction client = comp.FactionById(r.clientFactionId);
            Faction third = comp.factionStates.Select(f => f.faction).FirstOrDefault(f => f != null && f != client && !f.IsPlayer && !f.defeated && f.loadID != r.oldFactionId
                                                                                        && Diplomacy.Diplomatic(f) && FactionState.IsSimulated(f) && !f.HostileTo(Faction.OfPlayer) && !Tributaries.WasClient(f));
            if (client == null || third == null)
            {
                Log.Message("[LivingWorld:ui] tributary tab: no faction to make a war letter of, the tab has no A5 line");
                return;
            }
            holdWar = Diplomacy.StartWar(comp, third, client, "a war for the tour", ancient: false, announce: false);
            War war = holdWar;
            ChoiceLetter_TributaryWar letter = Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_TributaryWar>().FirstOrDefault(l => l.recordId == r.id && l.warId == war.id);
            if (letter == null)
            {
                Log.Error($"[LivingWorld] ui tour: no war letter for the war between {client.Name} and {third.Name}");
                return;
            }
            Tributaries.StandAside(letter);
            Find.LetterStack.RemoveLetter(letter);
        }

        /// <summary>The nearest town the colony could hold, one of a faction already at odds with it when there is one (the assault then changes no relation): see <see cref="HoldDialog"/>.</summary>
        private static CompSettlementLife HoldTarget(Map home)
        {
            CompSettlementLife best = null;
            bool bestHostile = false;
            float bestDistance = float.MaxValue;
            foreach (CompSettlementLife life in LivingWorldComponent.Instance.activeSettlements)
            {
                Settlement s = life.Settlement;
                Faction owner = s.Faction;
                if (!life.Active || owner == null || owner == Faction.OfEmpire || owner.def.permanentEnemy || s.HasMap || SettlementOps.Protected(s) || SettlementOps.SettlementCount(owner) < 2
                    || Tributaries.RecordFor(s.ID) != null || Tributaries.WasClient(owner) || Tributaries.CannotHold(s) != null) continue;
                bool hostile = owner.HostileTo(Faction.OfPlayer);
                float distance = home == null ? 0f : Find.WorldGrid.ApproxDistanceInTiles(home.Tile, s.Tile);
                if (best != null && (hostile != bestHostile ? !hostile : distance >= bestDistance)) continue;
                best = life;
                bestHostile = hostile;
                bestDistance = distance;
            }
            return best;
        }

        /// <summary>
        /// A freed captive of the nearest hostile town, made up for the shot: the town selected with its inspect pane showing "Friends inside: ..." under the defenders line, and the letter
        /// the friends send in the letter stack. Taken back by <see cref="CleanUpFriends"/> (the tour is never saved, so the chronicle entry stays).
        /// </summary>
        private static void FriendsInsideShot()
        {
            Find.World.UI.inspectPane.OpenTabType = null;
            Find.WorldSelector.ClearSelection();
            Map home = Find.AnyPlayerHomeMap;
            CompSettlementLife pick = LivingWorldComponent.Instance.activeSettlements
                .OrderBy(l => home == null ? 0f : Find.WorldGrid.ApproxDistanceInTiles(home.Tile, l.Settlement.Tile))
                .FirstOrDefault(l => l.Settlement.Faction != null && !l.Settlement.HasMap && TownMaps.Eligible(l.Settlement) && FriendsInside.SkipReason(l.Settlement) == null);
            if (pick == null)
            {
                Log.Message("[LivingWorld:ui] friends inside: no hostile town eligible, step skipped");
                return;
            }
            // Register prunes the oldest figure at the cap, and a pruned one cannot be put back.
            if (LivingWorldComponent.Instance.figures.Count >= Figures.MaxFigures)
            {
                Log.Message("[LivingWorld:ui] friends inside: the figure list is full (registering would prune a real figure), step skipped");
                return;
            }
            Settlement s = pick.Settlement;
            Pawn pawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(s.Faction.RandomPawnKind(), s.Faction, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true));
            Find.WorldPawns.PassToWorld(pawn);
            Figure figure = Figures.RegisterFreed(pawn, s, null);
            if (figure == null)
            {
                Find.WorldPawns.RemoveAndDiscardPawnViaGC(pawn);
                Log.Message("[LivingWorld:ui] friends inside: the freed captive could not be registered, step skipped");
                return;
            }
            friendsPawn = pawn;
            friendsFigure = figure;
            FriendsInside.SendLetter(s, new List<Figure> { figure }, FriendsInside.ShareFor(1));
            Letter last = Find.LetterStack.LettersListForReading.LastOrDefault();
            friendsLetter = last != null && last.Label.Resolve() == "LW_FriendsInsideLabel".Translate(s.Label.Named("TOWN")).CapitalizeFirst().Resolve() ? last : null;
            CameraJumper.TryJumpAndSelect(s);
            string line = FriendsInside.InspectLine(pick);
            Log.Message($"[LivingWorld:ui] friends inside: {s.LabelCap}: {line ?? "no line"}, letter {(friendsLetter != null ? "sent" : "missing")}");
            if (line == null || friendsLetter == null) Log.Error($"[LivingWorld] ui tour: friends inside at {s.LabelCap}: inspect line {line ?? "missing"}, letter {(friendsLetter != null ? "sent" : "missing")}");
        }

        /// <summary>The friends step's made-up captive, its letter and the pawn go again (a figure of the world's is never touched).</summary>
        private static void CleanUpFriends()
        {
            try
            {
                if (friendsLetter != null)
                {
                    if (Find.LetterStack.LettersListForReading.Contains(friendsLetter)) Find.LetterStack.RemoveLetter(friendsLetter);
                    Find.Archive.Remove(friendsLetter);
                }
                if (friendsFigure != null) LivingWorldComponent.Instance.figures.Remove(friendsFigure);
                if (friendsPawn != null && !friendsPawn.Discarded) Find.WorldPawns.RemoveAndDiscardPawnViaGC(friendsPawn);
                Figures.ResetCache();
            }
            catch (System.Exception e)
            {
                Log.Error($"[LivingWorld] ui tour friends clean-up failed: {e}");
            }
            finally
            {
                friendsLetter = null;
                friendsFigure = null;
                friendsPawn = null;
            }
        }

        /// <summary>
        /// The settlement tab of a town at war that the colony armed (a supply made up for the shot: +12 % on its defence): the arms line under the fame line.
        /// The nearest town whose faction is at peace with the colony and at war with another, else the nearest town of any faction diplomacy runs for.
        /// </summary>
        private static void ArmsTab()
        {
            CleanUpArms();
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Map home = Find.AnyPlayerHomeMap;
            var wars = new List<War>();
            CompSettlementLife pick = null;
            bool bestAtWar = false;
            float bestDistance = float.MaxValue;
            foreach (CompSettlementLife life in comp.activeSettlements)
            {
                Faction owner = life.Settlement.Faction;
                if (!life.Active || !Diplomacy.Diplomatic(owner)) continue;
                bool atWar = false;
                if (!owner.HostileTo(Faction.OfPlayer))
                {
                    ArmsTrade.QualifyingWars(comp, owner, wars);
                    atWar = wars.Count > 0;
                }
                float distance = home == null ? 0f : Find.WorldGrid.ApproxDistanceInTiles(home.Tile, life.Settlement.Tile);
                if (pick != null && (atWar != bestAtWar ? !atWar : distance >= bestDistance)) continue;
                pick = life;
                bestAtWar = atWar;
                bestDistance = distance;
            }
            if (pick == null)
            {
                Log.Message("[LivingWorld:ui] arms tab: no town, step skipped");
                return;
            }
            if (!bestAtWar) Log.Message("[LivingWorld:ui] arms tab: no town at war, the line shows without a war");
            Settlement s = pick.Settlement;
            Faction faction = s.Faction;
            armsShot = (pick, pick.armsSupplied, pick.armsFactionId);
            pick.armsFactionId = faction.loadID;
            pick.armsSupplied = 0.6f * Tuning.T.armsDefenceCap * (pick.garrison + 10f) * Tuning.T.armsSilverPerPoint;
            Find.WindowStack.TryRemove(typeof(FloatMenu), doCloseSound: false);
            Find.WorldSelector.ClearSelection();
            CameraJumper.TryShowWorld();
            CameraJumper.TryJumpAndSelect(s);
            nextFrame = () => Find.World.UI.inspectPane.OpenTabType = typeof(WITab_SettlementLife);
            ArmsTrade.QualifyingWars(comp, faction, wars);
            string enemies = string.Join(", ", wars.Select(w => comp.FactionById(w.Other(faction.loadID))?.Name));
            string line = ArmsTrade.TabLine(pick);
            Log.Message($"[LivingWorld:ui] arms tab: {s.LabelCap} of {faction.Name}, at war with {(enemies.Length > 0 ? enemies : "none")}, tab line: {line ?? "none"}");
            if (line == null) Log.Error($"[LivingWorld] ui tour: the arms line is missing from the tab of {s.LabelCap}");
        }

        /// <summary>The arms step's supply goes back as it was.</summary>
        private static void CleanUpArms()
        {
            if (!armsShot.HasValue) return;
            (CompSettlementLife town, float supplied, int factionId) = armsShot.Value;
            town.armsSupplied = supplied;
            town.armsFactionId = factionId;
            armsShot = null;
        }

        /// <summary>
        /// A war band camped before a town of village size or more, and a caravan of the colony's on the camp, selected, with the gizmo to attack the besiegers in the gizmo
        /// bar. A camp of the world's when there is one; else a hostile faction's band is sent from one of its towns and arrives at once (see <see cref="MakeCamp"/>).
        /// What the step made goes again in <see cref="CleanUpSiege"/>.
        /// </summary>
        /// <summary>
        /// The settlement tab of a town with more than one people (the peoples bar under the faith bar): the nearest town whose mix has two peoples of at least 5 %,
        /// else the town with the largest second entry. Selection only, nothing to clean up. A missing line while the part is on is an error, which fails the tour.
        /// </summary>
        private static void PeoplesShot()
        {
            if (!Dlc.Xenotypes)
            {
                Log.Message("[LivingWorld:ui] peoples: the part is off (no Biotech or switched off), step skipped");
                return;
            }
            Map home = Find.AnyPlayerHomeMap;
            float Second(CompSettlementLife s)
            {
                float best = 0f, second = 0f;
                if (s.xenoShares == null) return 0f;
                foreach (float v in s.xenoShares)
                {
                    if (v > best) (best, second) = (v, best);
                    else if (v > second) second = v;
                }
                return second;
            }
            IEnumerable<CompSettlementLife> towns = LivingWorldComponent.Instance.activeSettlements.Where(s => s.xenoKeys != null);
            CompSettlementLife pick = towns.Where(s => Second(s) >= 0.05f).OrderBy(s => home == null ? 0f : Find.WorldGrid.ApproxDistanceInTiles(home.Tile, s.Settlement.Tile)).FirstOrDefault()
                                      ?? towns.OrderByDescending(Second).FirstOrDefault();
            if (pick == null || Second(pick) <= 0f)
            {
                Log.Message("[LivingWorld:ui] peoples: no town with more than one people, step skipped");
                return;
            }
            Find.WorldSelector.ClearSelection();
            CameraJumper.TryJumpAndSelect(pick.Settlement);
            Find.World.UI.inspectPane.OpenTabType = typeof(WITab_SettlementLife);
            string line = Peoples.InspectLine(pick);
            string[] rows = Peoples.TabRows(pick, out _, out _);
            if (line == null || rows == null) Log.Error($"[LivingWorld:ui] peoples: {pick.Settlement.LabelCap} has no peoples line or rows (line {line ?? "null"}, rows {rows?.Length ?? -1})");
            else Log.Message($"[LivingWorld:ui] peoples: {pick.Settlement.LabelCap} ({pick.Settlement.Faction?.Name}): {line}; tab rows {rows.Length}");
        }

        private static void SiegeShot()
        {
            CleanUpSiege();
            Map home = Find.AnyPlayerHomeMap;
            WorldParty band = CampedBand(home) ?? MakeCamp(home);
            if (band == null) return;
            Settlement town = (Settlement)band.Destination;
            siegeTown = town;
            // Two colonists; one more (up to five) only while none of them may fight (a caravan of pacifists has the gizmo disabled).
            var pawns = new List<Pawn>();
            for (int i = 0; i < 5 && (pawns.Count < 2 || !pawns.Any(p => !p.WorkTagIsDisabled(WorkTags.Violent))); i++)
            {
                Pawn p = RoadChecks.TempColonist();
                if (p != null) pawns.Add(p);
            }
            if (pawns.Count == 0)
            {
                Log.Error("[LivingWorld] ui tour: siege: no colonist to send to the camp");
                return;
            }
            siegeCaravan = RoadChecks.MakeCaravan(band.Tile, pawns.ToArray());
            Find.WindowStack.TryRemove(typeof(FloatMenu), doCloseSound: false);
            Find.WorldSelector.ClearSelection();
            CameraJumper.TryShowWorld();
            CameraJumper.TryJumpAndSelect(siegeCaravan);
            // The command for this band (with two camps in reach the label names the faction and strength, as the gizmo does).
            List<Command_Action> gizmos = siegeCaravan.GetComponent<CompSiegeRelief>()?.GetGizmos().OfType<Command_Action>().ToList() ?? new List<Command_Action>();
            string label = gizmos.Count == 1 ? "LW_Siege_Gizmo".Translate(town.Label) : "LW_Siege_GizmoOf".Translate(town.Label, band.Faction.Name, Mathf.RoundToInt(band.strength));
            Command_Action gizmo = gizmos.FirstOrDefault(g => g.defaultLabel == label);
            string state = gizmo == null ? "missing" + (gizmos.Count > 0 ? $" (offered: {string.Join(" | ", gizmos.Select(g => g.defaultLabel))})" : "")
                : gizmo.Disabled ? "disabled: " + gizmo.disabledReason : gizmo.defaultLabel;
            Log.Message($"[LivingWorld:ui] siege: {band.Label} before {town.Label}, camp {band.Tile.tileId}, gizmo: {state}");
            if (gizmo == null || gizmo.Disabled) Log.Error($"[LivingWorld] ui tour: the siege gizmo of the caravan on the camp before {town.LabelCap} is {state}");
        }

        /// <summary>The camped band of the world's nearest the colony that a caravan on its camp could attack now (a hostile camp beside its town, not in a fight, on ground an encounter map can be made on); null when none.</summary>
        private static WorldParty CampedBand(Map home)
        {
            PlanetLayer surface = Find.WorldGrid.Surface;
            WorldParty best = null;
            float bestDistance = float.MaxValue;
            foreach (WorldParty p in WorldParty.All)
            {
                if (!p.Besieging || p.Destroyed || !p.Spawned || p.siegeEngagedTick >= 0 || p.Faction?.HostileTo(Faction.OfPlayer) != true || p.Destination is not Settlement s || !s.Spawned
                    || p.Tile.Layer != surface || p.Tile == s.Tile || !CaravanIncidentUtility.CanFireIncidentWhichWantsToGenerateMapAt(p.Tile)) continue;
                float distance = home == null || home.Tile.Layer != surface ? 0f : Find.WorldGrid.ApproxDistanceInTiles(home.Tile, p.Tile);
                if (best != null && distance >= bestDistance) continue;
                best = p;
                bestDistance = distance;
            }
            return best;
        }

        /// <summary>
        /// A camp made for the shot. E is a faction hostile to the colony with an active town FROM (its strongest); T the active town of village size or more nearest the colony
        /// whose owner is hostile to E and that has a camp tile, one not hostile to the colony first. E's band of <see cref="SiegeStrength"/> is launched from FROM (with room in
        /// the party budget, so it is a band and not a battle at once), stood on T and arrived: it camps. Null (and the skip logged) when there is no such pair.
        /// </summary>
        private static WorldParty MakeCamp(Map home)
        {
            if (!Sieges.Active || !LivingWorldMod.Settings.worldParties)
            {
                Log.Message("[LivingWorld:ui] siege: sieges or world parties are off, step skipped");
                return null;
            }
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            PlanetLayer surface = Find.WorldGrid.Surface;
            var froms = new List<(FactionState fs, CompSettlementLife from)>();
            foreach (FactionState fs in comp.factionStates)
            {
                Faction f = fs.faction;
                if (f == null || f.defeated || f.IsPlayer || !f.HostileTo(Faction.OfPlayer)) continue;
                CompSettlementLife from = null;
                foreach (CompSettlementLife s in fs.settlements)
                    if (s.Active && s.Settlement.Faction == f && s.Settlement.Spawned && s.Settlement.Tile.Layer == surface && (from == null || s.garrison > from.garrison)) from = s;
                if (from != null) froms.Add((fs, from));
            }
            CompSettlementLife target = null;
            (FactionState fs, CompSettlementLife from) attacker = default;
            bool bestHostile = false;
            float bestDistance = float.MaxValue;
            foreach (CompSettlementLife life in comp.activeSettlements)
            {
                Settlement s = life.Settlement;
                Faction owner = s.Faction;
                if (!life.Active || owner == null || owner.IsPlayer || !s.Spawned || s.HasMap || s.Tile.Layer != surface || Sieges.WindowTicks(life) <= 0) continue;
                bool hostile = owner.HostileTo(Faction.OfPlayer);
                float distance = home == null || home.Tile.Layer != surface ? 0f : Find.WorldGrid.ApproxDistanceInTiles(home.Tile, s.Tile);
                if (target != null && (hostile != bestHostile ? hostile : distance >= bestDistance)) continue;
                // E's town nearest T among the factions at war with its owner.
                int e = -1;
                float eDistance = float.MaxValue;
                for (int i = 0; i < froms.Count; i++)
                {
                    Faction f = froms[i].fs.faction;
                    if (f == owner || !f.HostileTo(owner)) continue;
                    float d = Find.WorldGrid.ApproxDistanceInTiles(froms[i].from.Settlement.Tile, s.Tile);
                    if (d >= eDistance) continue;
                    e = i;
                    eDistance = d;
                }
                if (e < 0 || Sieges.CampTile(s, PlanetTile.Invalid) == s.Tile) continue;
                target = life;
                attacker = froms[e];
                bestHostile = hostile;
                bestDistance = distance;
            }
            if (target == null)
            {
                Log.Message("[LivingWorld:ui] siege: no town to besiege, step skipped");
                return null;
            }
            LivingWorldSettings stored = LivingWorldMod.Stored;
            int maxParties = stored.maxParties;
            float food = target.Stock(LWDefOf.LW_Food);
            BandLaunch launch;
            try
            {
                stored.maxParties = Mathf.Max(maxParties, WorldParty.All.Count + PartyBudget.ReservedForPlayer + 1);
                launch = Military.LaunchBand(comp, attacker.fs, attacker.from, target, SiegeStrength);
            }
            finally
            {
                stored.maxParties = maxParties;
            }
            WorldParty band = launch.party;
            if (band == null)
            {
                Log.Error($"[LivingWorld] ui tour: siege: {attacker.fs.faction.Name}'s band against {target.Settlement.LabelCap} was fought at once, not launched");
                return null;
            }
            siegeBand = band;
            siegeFrom = attacker.from;
            siegeFood = (target, food);
            band.Tile = target.Settlement.Tile;
            if (band.kind.Worker.ArrivedAtDestination(band)) band.Disband();
            if (!band.Besieging)
            {
                Log.Error($"[LivingWorld] ui tour: siege: {band.Label} did not camp before {target.Settlement.LabelCap} ({(band.Destroyed ? "gone" : band.phase.ToString())})");
                return null;
            }
            return band;
        }

        /// <summary>The siege step's caravan goes, its band (if it made one) is disbanded with the strength back in FROM, and the besieged town's food is as it was before the camp.</summary>
        private static void CleanUpSiege()
        {
            try
            {
                if (siegeCaravan != null)
                {
                    Find.WorldSelector.ClearSelection();
                    RoadChecks.DisposeCaravan(siegeCaravan);
                }
                if (siegeBand != null && !siegeBand.Destroyed)
                {
                    siegeBand.Disband();
                    if (siegeFrom != null) siegeFrom.garrison += SiegeStrength;
                }
                if (siegeFood.HasValue)
                {
                    (CompSettlementLife town, float food) = siegeFood.Value;
                    int index = LWDefOf.LW_Food.index;
                    if (town.stock != null && index >= 0 && index < town.stock.Length) town.stock[index] = food;
                }
            }
            catch (System.Exception e)
            {
                Log.Error($"[LivingWorld] ui tour siege clean-up failed: {e}");
            }
            finally
            {
                siegeCaravan = null;
                siegeBand = null;
                siegeFrom = null;
                siegeFood = null;
                siegeTown = null;
            }
        }

        /// <summary>The hold steps' loose ends: the dialog and the assault map (if the tab step never ran), the made-up war, the old masters' relation, time as it was.</summary>
        private static void CleanUpHold()
        {
            try
            {
                Find.WindowStack.TryRemove(typeof(Dialog_NodeTree), doCloseSound: false);
                if (holdAssault != null)
                {
                    holdAssault.town.GetComponent<CompSettlementLife>().mapGarrison = -1f; // a fixture raid: no aftermath charge on the fixture town
                    TributaryChecks.Leave(holdAssault);
                    holdAssault = null;
                    Find.TickManager.CurTimeSpeed = holdSpeed;
                }
                if (holdWar != null)
                {
                    Diplomacy.EndWar(holdWar, null);
                    holdWar = null;
                }
                if (holdRelation.HasValue && Find.FactionManager.AllFactionsListForReading.Exists(f => f.loadID == holdRelation.Value.factionId))
                {
                    (int factionId, FactionRelationKind kind, int goodwill) = holdRelation.Value;
                    Faction old = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(f => f.loadID == factionId);
                    // As the tests put a relation back: both sides' goodwill and kind, each side told of its kind changing, no letter.
                    Faction player = Faction.OfPlayer;
                    FactionRelation ab = old.RelationWith(player), ba = player.RelationWith(old);
                    FactionRelationKind wasA = ab.kind, wasB = ba.kind;
                    ab.baseGoodwill = ba.baseGoodwill = goodwill;
                    ab.kind = ba.kind = kind;
                    if (wasA != kind) old.Notify_RelationKindChanged(player, wasA, canSendLetter: false, reason: null, GlobalTargetInfo.Invalid, out _);
                    if (wasB != kind) player.Notify_RelationKindChanged(old, wasB, canSendLetter: false, reason: null, GlobalTargetInfo.Invalid, out _);
                }
                holdRelation = null;
                holdTown = null;
            }
            catch (System.Exception e)
            {
                Log.Error($"[LivingWorld] ui tour hold clean-up failed: {e}");
            }
        }

        /// <summary>Every dialog and float menu the order steps open goes (a letter's dialog is a subclass of Dialog_NodeTree, a comms dialog too: TryRemove(typeof) would miss them).</summary>
        private static void CloseDialogs()
        {
            for (Window w = Find.WindowStack.WindowOfType<FloatMenu>(); w != null; w = Find.WindowStack.WindowOfType<FloatMenu>()) Find.WindowStack.TryRemove(w, doCloseSound: false);
            for (Window w = Find.WindowStack.WindowOfType<Dialog_NodeTree>(); w != null; w = Find.WindowStack.WindowOfType<Dialog_NodeTree>()) Find.WindowStack.TryRemove(w, doCloseSound: false);
            for (Window w = Find.WindowStack.WindowOfType<Dialog_MessageBox>(); w != null; w = Find.WindowStack.WindowOfType<Dialog_MessageBox>()) Find.WindowStack.TryRemove(w, doCloseSound: false);
        }

        /// <summary>The order steps' loose ends, taken back at the start of town-healthy and at the end of the tour.</summary>
        private static void CleanUpOrderSteps()
        {
            CloseDialogs();
            CleanUpMatters();
            CleanUpHostage();
            CleanUpRequestQuest();
            CleanUpVisit(ref commission);
            CleanUpVisit(ref purchase);
            CleanUpAid();
        }

        // ---- The comms console: military aid and requested traders ----

        private static DiaOption OptionLike(DiaNode root, string label) =>
            root.options.FirstOrDefault(o => BridgeChecks.AidRig.TextOf(o).StartsWith(label, System.StringComparison.Ordinal));

        /// <summary>The faction's own dialog as the console opens it (radio mode), over the colony map.</summary>
        private static Dialog_Negotiation OpenComms(BridgeChecks.AidRig r, DiaNode root)
        {
            Find.WorldSelector.ClearSelection();
            CameraJumper.TryHideWorld();
            var window = new Dialog_Negotiation(r.N, r.A, root, radioMode: true);
            Find.WindowStack.Add(window);
            return window;
        }

        /// <summary>The aid check's first case: an ally with two towns in reach, one sendable, so the option names the town that would send the fighters.</summary>
        private static void AidCall()
        {
            CloseDialogs(); // the road contract's offer (its record stays, for the open matters shot)
            CleanUpAid();
            Map home = Neighbourhood.Home;
            aidRig = home == null ? null : BridgeChecks.AidRig.Make(home);
            if (aidRig == null)
            {
                Log.Message($"[LivingWorld:ui] aid call: no ally with two towns in reach ({(home == null ? "no colony" : BridgeChecks.AidRig.WhyNot)}), step skipped");
                return;
            }
            aidRig.Garrisons(300f, 2000f);
            ShowAid(expectReady: true);
        }

        /// <summary>The same dialog with no town in reach: the option is greyed with the reason.</summary>
        private static void AidRefused()
        {
            CloseDialogs();
            if (aidRig == null) return;
            aidRig.Garrisons(400f, 400f);
            aidRig.SetReach(aidRig.d1 - 1f);
            ShowAid(expectReady: false);
        }

        private static void ShowAid(bool expectReady)
        {
            string label = "RequestMilitaryAid".Translate(-Faction.OfPlayer.CalculateAdjustedGoodwillChange(aidRig.A, -25)).Resolve();
            DiaNode root = FactionDialogMaker.FactionDialogFor(aidRig.N, aidRig.A);
            DiaOption option = OptionLike(root, label);
            OpenComms(aidRig, root);
            MilitaryAid.AidPlan plan = MilitaryAid.Plan(aidRig.A, aidRig.map);
            Log.Message($"[LivingWorld:ui] aid {(expectReady ? "call" : "refused")}: {aidRig.A.Name}, plan {plan.state} from {plan.source?.Label ?? "nowhere"}; option: " +
                        (option == null ? "missing" : option.disabled ? "disabled (" + option.disabledReason + ")" : BridgeChecks.AidRig.TextOf(option)));
            if (option == null || option.disabled == expectReady || plan.state != (expectReady ? AidState.Ready : AidState.Refused))
                Log.Error($"[LivingWorld] ui tour: the aid option of {aidRig.A.Name} is {(option == null ? "missing" : option.disabled ? "disabled" : "enabled")} with the plan {plan.state}, expected {(expectReady ? "an enabled option naming the town" : "a refusal")}");
        }

        /// <summary>The picker of the Request trader option, as a player gets to it: the option, the kinds node, one kind's list of towns that could send the caravan.</summary>
        private static void RequestTrader()
        {
            CloseDialogs();
            CleanUpAid();
            Map home = Neighbourhood.Home;
            traderRig = home == null ? null : BridgeChecks.TraderRig(home);
            if (traderRig == null)
            {
                Log.Message($"[LivingWorld:ui] request trader: no ally with two towns that can send a caravan ({(home == null ? "no colony" : BridgeChecks.AidRig.WhyNot)}), step skipped");
                return;
            }
            RequestedTraders.LastKindNode = null;
            DiaNode root = FactionDialogMaker.FactionDialogFor(traderRig.N, traderRig.A);
            DiaOption option = OptionLike(root, "RequestTrader".Translate(-Faction.OfPlayer.CalculateAdjustedGoodwillChange(traderRig.A, -15)).Resolve());
            List<DiaOption> kinds = option == null || option.disabled || option.link == null ? new List<DiaOption>() : BridgeChecks.KindsWithTowns(option.link);
            if (kinds.Count == 0)
            {
                Log.Error($"[LivingWorld] ui tour: the Request trader option of {traderRig.A.Name} is {(option == null ? "missing" : option.disabled ? "disabled: " + option.disabledReason : "without a choice of town")}");
                return;
            }
            Dialog_Negotiation window = OpenComms(traderRig, root);
            window.GotoNode(kinds[0].link);
            Log.Message($"[LivingWorld:ui] request trader: {traderRig.A.Name}, {BridgeChecks.AidRig.TextOf(kinds[0])}: {string.Join(" | ", kinds[0].link.options.Where(o => o.action != null).Select(BridgeChecks.AidRig.TextOf))}");
        }

        /// <summary>The comms steps' dialogs and rigs: the rigs put the factions' relations, towns, tuning and cooldowns back.</summary>
        private static void CleanUpAid()
        {
            if (aidRig == null && traderRig == null) return;
            CloseDialogs();
            foreach (BridgeChecks.AidRig r in new[] { aidRig, traderRig })
            {
                try
                {
                    r?.Dispose();
                }
                catch (System.Exception e)
                {
                    Log.Error($"[LivingWorld] ui tour aid clean-up failed: {e}");
                }
            }
            aidRig = traderRig = null;
        }

        // ---- A visiting merchant: purchase orders and commissions ----

        /// <summary>A merchant of a town of the world, made up for a shot: the town's market and the faction's relation and treasury as they were are put back by <see cref="End"/>.</summary>
        private sealed class TourVisit
        {
            public CompSettlementLife life;
            public FactionState fs;
            public Figure figure;
            public Caravan caravan;
            public readonly List<System.Action> undo = new List<System.Action>();
            public Settlement Town => life.Settlement;
            public Map Home;

            public void End()
            {
                try
                {
                    Find.Selector.ClearSelection();
                    if (caravan != null)
                    {
                        Find.WorldSelector.ClearSelection();
                        RoadChecks.DisposeCaravan(caravan);
                        caravan = null;
                    }
                    if (figure != null)
                    {
                        figure.ClearCommission(); // no refund: the made-up order never took silver from the treasury
                        LivingWorldComponent.Instance.figures.Remove(figure);
                        Figures.ResetCache();
                        Pawn p = figure.pawn;
                        if (p != null && !p.Discarded)
                        {
                            if (p.Spawned) p.DeSpawn();
                            if (!Find.WorldPawns.Contains(p)) Find.WorldPawns.PassToWorld(p);
                            Find.WorldPawns.RemoveAndDiscardPawnViaGC(p);
                        }
                        figure = null;
                    }
                }
                catch (System.Exception e)
                {
                    Log.Error($"[LivingWorld] ui tour merchant clean-up failed: {e}");
                }
                for (int i = undo.Count - 1; i >= 0; i--) undo[i]();
                undo.Clear();
            }
        }

        private static void CleanUpVisit(ref TourVisit visit)
        {
            visit?.End();
            visit = null;
        }

        /// <summary>
        /// A merchant (a figure, not on the map) of the nearest town of the world that has none, reachable from the colony, not hostile when there is one that is not; the town is
        /// <paramref name="prepare"/>d with its market snapshotted (false: another town). Null when there is none or registering a figure would prune a real one.
        /// </summary>
        private static TourVisit MakeVisit(Map home, System.Func<CompSettlementLife, bool> prepare)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (!LivingWorldMod.Settings.figures || comp.figures.Count >= Figures.MaxFigures) return null;
            IEnumerable<(FactionState fs, CompSettlementLife life)> towns = comp.factionStates
                .Where(x => x.faction != null && !x.faction.defeated && !x.faction.def.permanentEnemy && FactionState.IsSimulated(x.faction))
                .SelectMany(x => x.settlements.Where(s => s.Active && s.Settlement.Faction == x.faction && s.Settlement.Spawned && Figures.FindFor(s.Settlement.ID, FigureRole.Merchant) == null
                                                          && Find.WorldReachability.CanReach(home.Tile, s.Settlement.Tile)).Select(s => (fs: x, life: s)))
                .OrderBy(t => t.fs.faction.HostileTo(Faction.OfPlayer) ? 1 : 0).ThenBy(t => Find.WorldGrid.ApproxDistanceInTiles(home.Tile, t.life.Settlement.Tile)).ToList();
            foreach ((FactionState fs, CompSettlementLife life) in towns)
            {
                if (life.consumptionPerCapita == null) SettlementEconomy.RecomputeProfile(life);
                var visit = new TourVisit { fs = fs, life = life, Home = home };
                visit.undo.Add(CommissionChecks.Relax(fs.faction));
                var snap = new CommissionChecks.MarketSnap(life);
                float treasury = fs.treasury;
                visit.undo.Add(() =>
                {
                    snap.Restore();
                    fs.treasury = treasury;
                });
                if (!prepare(life))
                {
                    visit.End();
                    continue;
                }
                Pawn p = PawnGenerator.GeneratePawn(fs.faction.RandomPawnKind(), fs.faction);
                Find.WorldPawns.PassToWorld(p);
                visit.figure = p.Faction == fs.faction ? Figures.Register(p, FigureRole.Merchant, life.Settlement) : null;
                if (visit.figure == null)
                {
                    Find.WorldPawns.RemoveAndDiscardPawnViaGC(p);
                    visit.End();
                    continue;
                }
                return visit;
            }
            return null;
        }

        /// <summary>The merchant walks onto the colony map (not through the entry that tells their order: the shot is about the window).</summary>
        private static void PutOnMap(TourVisit visit)
        {
            Pawn p = visit.figure.pawn;
            if (p.Spawned) return;
            if (Find.WorldPawns.Contains(p)) Find.WorldPawns.RemovePawn(p);
            GenSpawn.Spawn(p, CellFinder.RandomClosewalkCellNear(visit.Home.Center, visit.Home, 8), visit.Home);
        }

        /// <summary>Stock for three orders over the reserve of every commodity the town could make for an order (so every option of the menu is a quote); false when it makes none.</summary>
        private static bool MakeSurplus(CompSettlementLife life)
        {
            TechLevel tech = PurchaseOrders.TechOf(life.Settlement.Faction);
            bool any = false;
            foreach (CommodityDef c in PurchaseOrders.Orderable)
            {
                float was = life.stock[c.index];
                life.stock[c.index] = 1e6f;
                PurchaseQuote q = PurchaseOrders.Quote(life, c, tech);
                life.stock[c.index] = was;
                if (!q.Ok) continue;
                life.stock[c.index] = 1.2f * life.TargetStock(c) + 3f * q.units;
                any = true;
            }
            return any;
        }

        /// <summary>The visiting merchant selected on the colony map, and the menu their "Order goods" command opens (the options are the quotes, or why not).</summary>
        private static void PurchaseMenu()
        {
            CloseDialogs();
            CleanUpAid();
            CleanUpVisit(ref purchase);
            Map home = Neighbourhood.Home;
            if (!PurchaseOrders.Active || home == null)
            {
                Log.Message("[LivingWorld:ui] purchase order: off or no colony, step skipped");
                return;
            }
            purchase = MakeVisit(home, MakeSurplus);
            if (purchase == null)
            {
                Log.Message("[LivingWorld:ui] purchase order: no town with a merchant to make and goods to sell, step skipped");
                return;
            }
            PutOnMap(purchase);
            Pawn p = purchase.figure.pawn;
            CameraJumper.TryHideWorld();
            CameraJumper.TryJumpAndSelect(p);
            Command_Action gizmo = PurchaseOrders.Gizmos(p).OfType<Command_Action>().FirstOrDefault();
            List<FloatMenuOption> options = PurchaseOrders.MenuOptions(purchase.figure, home);
            Find.WindowStack.Add(new FloatMenu(options) { vanishIfMouseDistant = false });
            Log.Message($"[LivingWorld:ui] purchase order: {purchase.figure.name} of {purchase.Town.LabelCap}, command {(gizmo == null ? "missing" : gizmo.Disabled ? "disabled: " + gizmo.disabledReason : "ready")}; menu: {string.Join(" | ", options.Select(o => o.Label))}");
            if (gizmo == null || gizmo.Disabled || !options.Any(o => !o.Disabled)) Log.Error($"[LivingWorld] ui tour: the purchase order command of {purchase.figure.name} is {(gizmo == null ? "missing" : gizmo.Disabled ? "disabled" : "ready")} and the menu has {options.Count(o => !o.Disabled)} quotes");
        }

        /// <summary>The first quote's confirmation (never confirmed: placing the order would take the goods from the town).</summary>
        private static void PurchaseConfirm()
        {
            CloseDialogs();
            if (purchase == null) return;
            FloatMenuOption quote = PurchaseOrders.MenuOptions(purchase.figure, purchase.Home).FirstOrDefault(o => !o.Disabled);
            if (quote == null)
            {
                Log.Error("[LivingWorld] ui tour: no quote to confirm");
                return;
            }
            quote.action();
            Log.Message($"[LivingWorld:ui] purchase confirm: {quote.Label}, dialog open {Find.WindowStack.WindowOfType<Dialog_MessageBox>() != null}");
            if (Find.WindowStack.WindowOfType<Dialog_MessageBox>() == null) Log.Error("[LivingWorld] ui tour: the purchase confirmation did not open");
        }

        /// <summary>An open order of the merchant's: some goods the colony can make, at the price an offer would have asked, due in the usual time (no silver is set aside: <see cref="TourVisit.End"/> clears it without a refund).</summary>
        private static CommissionGood MakeOrder(Figure f)
        {
            CommissionGood good = Commodities.All.Where(c => !c.commissionGoods.NullOrEmpty()).SelectMany(c => c.commissionGoods).FirstOrDefault(g => g.thing != null);
            if (good == null) return null;
            f.commissionDef = good.thing;
            f.commissionCount = good.count;
            f.commissionPrice = Mathf.RoundToInt(good.thing.BaseMarketValue * good.count * Commissions.PriceFactor / 5f) * 5;
            f.commissionDue = Find.TickManager.TicksGame + GenDate.TicksPerDay * Commissions.DueDays;
            f.commissionId = LivingWorldComponent.Instance.NextId();
            return good;
        }

        /// <summary>
        /// A caravan of the colony at the merchant's town with the goods of their open order, selected, and the real "Hand over the order" command pressed (its confirmation opens;
        /// it is never confirmed, so no goods or silver move).
        /// </summary>
        private static void CommissionHandover()
        {
            CloseDialogs();
            CleanUpVisit(ref purchase);
            CleanUpVisit(ref commission);
            Map home = Neighbourhood.Home;
            commission = home == null ? null : MakeVisit(home, _ => true);
            CommissionGood good = commission == null ? null : MakeOrder(commission.figure);
            if (good == null)
            {
                Log.Message("[LivingWorld:ui] commission handover: no town with a merchant to make or no goods to ask for, step skipped");
                return;
            }
            commission.caravan = CommissionChecks.TownCaravan(commission.Town, (good.thing, good.count));
            if (commission.caravan == null)
            {
                Log.Message("[LivingWorld:ui] commission handover: no colonist to send, step skipped");
                return;
            }
            CameraJumper.TryShowWorld();
            CameraJumper.TryJumpAndSelect(commission.caravan);
            string label = "LW_Handover_Label".Translate().Resolve();
            Command_Action command = commission.life.GetCaravanGizmos(commission.caravan).OfType<Command_Action>().FirstOrDefault(c => c.defaultLabel != null && c.defaultLabel.StartsWith(label));
            if (command == null || command.Disabled)
            {
                Log.Error($"[LivingWorld] ui tour: the handover command at {commission.Town.LabelCap} is {(command == null ? "missing" : "disabled: " + command.disabledReason)}");
                return;
            }
            command.action();
            Log.Message($"[LivingWorld:ui] commission handover: {commission.figure.name} of {commission.Town.LabelCap} wants {good.count} {good.thing.label} for {commission.figure.commissionPrice}, dialog open {Find.WindowStack.WindowOfType<Dialog_MessageBox>() != null}");
            if (Find.WindowStack.WindowOfType<Dialog_MessageBox>() == null) Log.Error("[LivingWorld] ui tour: the handover confirmation did not open");
        }

        // ---- A trade request at a short town ----

        /// <summary>
        /// The vanilla trade request quest made the way the quest checks make it, at a town of the world made short of one thing the colony could be asked for (every other
        /// request-offering town is busy, so the town pick has one to choose): the quest is made available, its letter sent, and the quests tab opened on it. It is never accepted.
        /// </summary>
        private static void TradeRequestQuest()
        {
            CloseDialogs();
            CleanUpVisit(ref commission);
            CleanUpRequestQuest();
            Map home = Neighbourhood.Home;
            QuestScriptDef script = DefDatabase<QuestScriptDef>.GetNamedSilentFail("TradeRequest");
            if (!TradeRequests.Active || home == null || script == null)
            {
                Log.Message("[LivingWorld:ui] trade request: off, no colony or no script, step skipped");
                return;
            }
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Settlement town = comp.activeSettlements.Select(l => l.Settlement)
                .Where(s => s.Spawned && s.GetComponent<TradeRequestComp>() != null && !s.Faction.def.permanentEnemy && TradeRequests.Feasible(home.Tile, s))
                .OrderBy(s => s.Faction.HostileTo(Faction.OfPlayer) ? 1 : 0).ThenBy(s => Find.WorldGrid.ApproxDistanceInTiles(home.Tile, s.Tile)).FirstOrDefault();
            CompSettlementLife life = town?.GetComponent<CompSettlementLife>();
            if (life == null)
            {
                Log.Message("[LivingWorld:ui] trade request: no town a request could be made at, step skipped");
                return;
            }
            // The town and the faction's standing as they were, and the quest tags of every settlement (the quest tags the one it names).
            var snap = new CommissionChecks.MarketSnap(life);
            requestUndo.Add(snap.Restore);
            requestUndo.Add(CommissionChecks.Relax(town.Faction));
            foreach (Settlement s in Find.WorldObjects.SettlementBases)
            {
                List<string> tags = s.questTags?.ToList();
                Settlement settlement = s;
                requestUndo.Add(() => settlement.questTags = tags);
                if (s == town || s.GetComponent<TradeRequestComp>() is not TradeRequestComp busy) continue;
                int was = busy.expiration;
                busy.expiration = Find.TickManager.TicksGame + 1000;
                requestUndo.Add(() => busy.expiration = was);
            }
            // Every commodity at ease but one: no stock, no imports and no output of it.
            life.importsDaily = new float[Commodities.Count];
            foreach (CommodityDef c in Commodities.All)
            {
                life.importsDaily[c.index] = 10f * life.DailyConsumption(c);
                if (c.index < life.stock.Length) life.stock[c.index] = 4f * life.TargetStock(c);
            }
            CommodityDef lacking = TradeRequests.Requestable.FirstOrDefault(c => life.DailyConsumption(c) > 0f);
            if (lacking == null)
            {
                Log.Message($"[LivingWorld:ui] trade request: {town.LabelCap} consumes nothing a request could ask for, step skipped");
                CleanUpRequestQuest();
                return;
            }
            life.stock[lacking.index] = 0f;
            life.importsDaily[lacking.index] = 0f;
            if (life.producedDaily != null && lacking.index < life.producedDaily.Length) life.producedDaily[lacking.index] = 0f;
            if (life.productionPerCapita != null && lacking.index < life.productionPerCapita.Length) life.productionPerCapita[lacking.index] = 0f;
            var slate = new Slate();
            slate.Set("map", home);
            if (!script.root.TestRun(slate.DeepCopy()))
            {
                Log.Message($"[LivingWorld:ui] trade request: the script does not run at {town.LabelCap} (short of {lacking.defName}), step skipped");
                CleanUpRequestQuest();
                return;
            }
            requestLetters = new HashSet<Letter>(Find.LetterStack.LettersListForReading);
            requestQuest = QuestUtility.GenerateQuestAndMakeAvailable(script, slate);
            QuestPart_InitiateTradeRequest part = requestQuest?.PartsListForReading.OfType<QuestPart_InitiateTradeRequest>().FirstOrDefault();
            if (part == null)
            {
                Log.Error("[LivingWorld] ui tour: the TradeRequest quest has no trade request part");
                CleanUpRequestQuest();
                return;
            }
            QuestUtility.SendLetterQuestAvailable(requestQuest);
            Find.MainTabsRoot.SetCurrentTab(MainButtonDefOf.Quests, playSound: false);
            (MainButtonDefOf.Quests.TabWindow as MainTabWindow_Quests)?.Select(requestQuest);
            Log.Message($"[LivingWorld:ui] trade request: {part.requestedCount} {part.requestedThingDef?.label} at {part.settlement?.LabelCap} (short town {town.LabelCap} of {lacking.defName}), quest '{requestQuest.name}'");
            if (part.settlement != town) Log.Error($"[LivingWorld] ui tour: the trade request names {part.settlement?.LabelCap}, not the short town {town.LabelCap}");
        }

        /// <summary>The trade request step's quest, its letters, and the town's market, tags and the others' requests as they were.</summary>
        private static void CleanUpRequestQuest()
        {
            if (requestQuest == null && requestUndo.Count == 0) return;
            try
            {
                Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
                if (requestQuest != null)
                {
                    if (requestQuest.State == QuestState.Ongoing) requestQuest.End(QuestEndOutcome.Unknown, sendLetter: false, playSound: false);
                    requestQuest.CleanupQuestParts();
                    Find.QuestManager.Remove(requestQuest);
                }
                foreach (Letter l in Find.LetterStack.LettersListForReading.Where(l => requestLetters != null && !requestLetters.Contains(l)).ToList())
                {
                    Find.LetterStack.RemoveLetter(l);
                    Find.Archive.Remove(l);
                }
            }
            catch (System.Exception e)
            {
                Log.Error($"[LivingWorld] ui tour trade request clean-up failed: {e}");
            }
            finally
            {
                for (int i = requestUndo.Count - 1; i >= 0; i--) requestUndo[i]();
                requestUndo.Clear();
                requestQuest = null;
                requestLetters = null;
            }
        }

        // ---- A captured warlord: the offer letter ----

        /// <summary>
        /// A warlord of a hostile faction taken captive by the colony as the game does it (spawned on the colony map, made a prisoner: the capture is recorded), the faction able to
        /// pay, and the real offer made (the daily check, told the wait is over): its letter is opened over the colony map with the prisoner selected. It counts as the faction's
        /// hostage, so the letter offers peace for their return when the faction has goodwill to give. The record, figure and pawn go again by <see cref="CleanUpHostage"/>.
        /// </summary>
        private static void HostageLetter()
        {
            CloseDialogs();
            CleanUpVisit(ref commission);
            CleanUpRequestQuest(); // the quests tab of the step before closes with it
            CleanUpHostage();
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Map home = Neighbourhood.Home;
            if (!Hostages.Active || home == null || comp.figures.Count >= Figures.MaxFigures)
            {
                Log.Message("[LivingWorld:ui] hostage letter: hostages are off, no colony or the figure list is full (registering would prune a real figure), step skipped");
                return;
            }
            Settlement town = null;
            foreach (Faction f in Find.FactionManager.AllFactionsListForReading)
            {
                if (!f.HostileTo(Faction.OfPlayer) || !Diplomacy.Diplomatic(f) || !FactionState.IsSimulated(f) || PlayerDiplomacy.PeaceCapped(f)) continue;
                town = comp.activeSettlements.Select(l => l.Settlement).FirstOrDefault(s => s.Faction == f && Figures.FindFor(s.ID, FigureRole.Warlord) == null);
                if (town != null) break;
            }
            if (town == null)
            {
                Log.Message("[LivingWorld:ui] hostage letter: no hostile faction with goodwill to give and a town without a warlord, step skipped");
                return;
            }
            Faction foe = town.Faction;
            Pawn pawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(foe.RandomPawnKind(), foe, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true, canGeneratePawnRelations: false));
            Find.WorldPawns.PassToWorld(pawn);
            Figure warlord = pawn.Faction == foe ? Figures.Register(pawn, FigureRole.Warlord, town) : null;
            if (warlord == null)
            {
                Find.WorldPawns.RemoveAndDiscardPawnViaGC(pawn);
                Log.Message("[LivingWorld:ui] hostage letter: the warlord could not be registered, step skipped");
                return;
            }
            hostagePawn = pawn;
            hostageFigure = warlord;
            FactionState fs = comp.StateFor(foe);
            hostageTreasury = (fs, fs.treasury);
            fs.treasury = Mathf.Max(fs.treasury, 5000f); // they can pay: both the silver and the peace are on offer
            Find.WorldPawns.RemovePawn(pawn);
            GenSpawn.Spawn(pawn, CellFinder.RandomClosewalkCellNear(home.Center, home, 10), home);
            pawn.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Prisoner);
            PrisonerRecord record = comp.prisoners.FirstOrDefault(r => r.pawn == pawn);
            Prisoners.TestOfferNow = true;
            try
            {
                Prisoners.DailyCheck(comp);
            }
            finally
            {
                Prisoners.TestOfferNow = false;
            }
            hostageLetter = Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_Ransom>().FirstOrDefault(l => l.prisoner == pawn);
            Messages.Clear(); // the capture's message would hang over the letter
            CameraJumper.TryHideWorld();
            CameraJumper.TryJumpAndSelect(pawn);
            Log.Message($"[LivingWorld:ui] hostage letter: {pawn.LabelShort} of {town.LabelCap} ({foe.Name}), record {(record == null ? "missing" : record.lw_kind.ToString())}, counts {Hostages.CountingFor(foe)?.pawn == pawn}, " +
                        $"letter {(hostageLetter == null ? "missing" : $"'{hostageLetter.Label}' amount {hostageLetter.amount} peace {hostageLetter.peace}")}, inspect: {pawn.GetInspectString().Replace('\n', '/')}");
            if (record == null || hostageLetter == null || !hostageLetter.peace) Log.Error($"[LivingWorld] ui tour: the captured warlord of {town.LabelCap} has {(record == null ? "no record" : hostageLetter == null ? "no offer letter" : "an offer without peace")}");
            hostageLetter?.OpenLetter();
        }

        /// <summary>The captive's letter, record, figure and pawn go (the record without the ending a release would chronicle), and the faction's treasury is as it was.</summary>
        private static void CleanUpHostage()
        {
            if (hostagePawn == null) return;
            try
            {
                LivingWorldComponent comp = LivingWorldComponent.Instance;
                CloseDialogs();
                Find.Selector.ClearSelection();
                if (hostageLetter != null)
                {
                    if (Find.LetterStack.LettersListForReading.Contains(hostageLetter)) Find.LetterStack.RemoveLetter(hostageLetter);
                    Find.Archive.Remove(hostageLetter);
                }
                comp.prisoners.RemoveAll(r => r.pawn == hostagePawn);
                if (hostageFigure != null) comp.figures.Remove(hostageFigure);
                Figures.ResetCache();
                if (!hostagePawn.Discarded)
                {
                    if (hostagePawn.Spawned) hostagePawn.DeSpawn();
                    if (!Find.WorldPawns.Contains(hostagePawn)) Find.WorldPawns.PassToWorld(hostagePawn);
                    Find.WorldPawns.RemoveAndDiscardPawnViaGC(hostagePawn);
                }
                if (hostageTreasury.HasValue) hostageTreasury.Value.fs.treasury = hostageTreasury.Value.treasury;
                Messages.Clear(); // the capture's message would hang over the next shot
            }
            catch (System.Exception e)
            {
                Log.Error($"[LivingWorld] ui tour hostage clean-up failed: {e}");
            }
            finally
            {
                hostagePawn = null;
                hostageFigure = null;
                hostageLetter = null;
                hostageTreasury = null;
            }
        }

        // ---- The Region page's open matters ----

        /// <summary>
        /// The Region page with several rows: besides what the tour made before (the envoy, the blood feud, the road contract offer, the captured warlord, whichever are still
        /// there), an aid request, a war request and a commission are made up. The page builds its rows when it opens, so they are made first.
        /// </summary>
        private static void OpenMatters(MainButtonDef chronicle)
        {
            CloseDialogs(); // the hostage letter's
            CleanUpMatters();
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Map home = Neighbourhood.Home;
            List<Settlement> towns = comp.activeSettlements.Select(l => l.Settlement)
                .OrderBy(s => home == null ? 0f : Find.WorldGrid.ApproxDistanceInTiles(home.Tile, s.Tile)).Take(20).ToList();
            Settlement a = towns.FirstOrDefault(), b = a == null ? null : towns.FirstOrDefault(s => s.Faction != a.Faction);
            if (a != null && b != null)
            {
                mattersAid = new AidRequest
                {
                    id = comp.NextId(), settlementId = a.ID, settlementName = a.Label, commodity = Commodities.All[0], wanted = 300f, delivered = 100f,
                    deadlineTicks = Find.TickManager.TicksGame + 5 * GenDate.TicksPerDay,
                };
                comp.aidRequests.Add(mattersAid);
                mattersWar = Demands.AddWarRequest(a.Faction, b, 400, 2);
                mattersSeeded += 2;
            }
            mattersOrder = home == null ? null : MakeVisit(home, _ => true);
            if (mattersOrder != null && MakeOrder(mattersOrder.figure) != null) mattersSeeded++;
            else CleanUpVisit(ref mattersOrder);
            Find.WorldSelector.ClearSelection();
            Find.Selector.ClearSelection();
            // Time stands still while the page shows (the captive would otherwise try to escape and say so over it).
            mattersSpeed ??= Find.TickManager.CurTimeSpeed;
            Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
            Messages.Clear();
            Find.MainTabsRoot.SetCurrentTab(chronicle, playSound: false);
            Find.WindowStack.WindowOfType<MainTabWindow_Chronicle>()?.SelectPage(1);
            Log.Message($"[LivingWorld:ui] open matters: made up {mattersSeeded} (an aid request, a war request, a commission), road contract open {RoadContracts.OpenContract() != null}, hostage held {hostagePawn != null}");
        }

        private static void CleanUpMatters()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (mattersAid != null) comp.aidRequests.Remove(mattersAid);
            if (mattersWar != null) comp.warRequests.Remove(mattersWar);
            mattersAid = null;
            mattersWar = null;
            mattersSeeded = 0;
            CleanUpVisit(ref mattersOrder);
            if (mattersSpeed.HasValue) Find.TickManager.CurTimeSpeed = mattersSpeed.Value;
            mattersSpeed = null;
        }

        /// <summary>At the end the tour hands the world back: a town map still on screen goes, the colony's map is current again.</summary>
        private static void CleanUpTownShots()
        {
            try
            {
                TownShots.Clear();
            }
            catch (System.Exception e)
            {
                Log.Error($"[LivingWorld] ui tour town shot clean-up failed: {e}");
            }
        }

        /// <summary>A heatmap on, centred on the colony, or the war fronts on, centred on something that shows them (see <see cref="WarShotTarget"/>), with how many towns are in each band (or the wars, fronts, battles and lines) logged.</summary>
        private static void OverlayShot(WorldOverlayMode mode, CommodityDef commodity)
        {
            Find.WindowStack.TryRemove(typeof(FloatMenu), doCloseSound: false);
            WorldOverlay.SetMode(mode, commodity);
            Find.WorldSelector.ClearSelection();
            CameraJumper.TryShowWorld();
            Map home = Find.AnyPlayerHomeMap;
            if (mode == WorldOverlayMode.WarFronts)
            {
                // Wars, battles and marching bands are rarely near the colony: the shot is centred on the nearest thing that has one, at the game's playing zoom
                // (close enough to see a front's band and a marker's halo, which the expanded town icons at a distance would hide).
                PlanetTile at = WarShotTarget(home, out string why);
                if (at.Valid)
                {
                    Find.WorldCameraDriver.ResetAltitude();
                    CameraJumper.TryJump(at);
                }
                Log.Message($"[LivingWorld:ui] war shot centred on: {why}");
            }
            else if (mode == WorldOverlayMode.Trade)
            {
                PlanetTile at = TradeShotTarget(home, out string why);
                if (at.Valid)
                {
                    Find.WorldCameraDriver.ResetAltitude();
                    CameraJumper.TryJump(at);
                }
                Log.Message($"[LivingWorld:ui] trade shot centred on: {why}");
            }
            else if (home != null) CameraJumper.TryJump(home.Tile);
            // Regenerated now, so the towns' bands are worked out and can be logged (the layer would draw them on its next frame anyway).
            var tint = Find.WorldGrid.Surface.GetLayer<WorldDrawLayer_LWBorders>();
            if (mode != WorldOverlayMode.Trade) tint?.RegenerateNow(); // Trade routes draws no tint: a full rebuild is wasted
            if (mode == WorldOverlayMode.WarFronts) WarSummary(tint);
            else if (mode == WorldOverlayMode.Trade) TradeSummary();
            else Log.Message($"[LivingWorld:ui] overlay {WorldOverlay.ModeLabel(mode, commodity)}: usable={WorldOverlay.CannotUse(mode) == null} legend={OverlayLegend.SwatchCount(mode, commodity)} swatches, " +
                        $"bands: {WorldOverlay.HeatSummary() ?? "none"}, tint {tint?.LastVerts ?? 0} vertices full regen {tint?.LastFullRegenMs ?? 0d:F1} ms, legend box {OverlayLegend.BoxRect()}");
        }

        /// <summary>
        /// Where the war fronts shot looks: a tile on the border of two factions at war (the one nearest the newest battle marker of the window, else the colony), else
        /// the newest battle marker, else a marching war band that has a line, else the colony. <paramref name="why"/> says which, for the log.
        /// </summary>
        private static PlanetTile WarShotTarget(Map home, out string why)
        {
            PlanetLayer surface = Find.WorldGrid.Surface;
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            var battles = new List<ChronicleEntry>();
            WorldDrawLayer_LWOverlayMarks.ScanBattles(comp?.chronicle, surface, SimClock.TicksAbs, battles, out _, out _);
            // The shot is about the fronts first: the front tile nearest the newest battle marker (so the marker is in the frame when a battle was fought on one), else the
            // one nearest the colony. A marker alone is the fallback for a world with no front.
            ChronicleEntry newest = battles.Count > 0 ? battles[0] : null; // newest first
            TerritorySnapshot snap = Territory.Current;
            if (snap != null && Territory.Ready && WorldOverlay.WarCount > 0)
            {
                PlanetTile reference = newest != null ? newest.tile : home != null ? home.Tile : PlanetTile.Invalid;
                var neighbours = new List<PlanetTile>();
                PlanetTile best = PlanetTile.Invalid;
                float bestDistance = float.MaxValue;
                foreach (int t in snap.Claimed)
                {
                    int own = snap.FactionIdAt(t);
                    surface.GetTileNeighbors(t, neighbours);
                    bool front = false;
                    foreach (PlanetTile nb in neighbours)
                        if (WorldOverlay.AtWar(own, snap.FactionIdAt(nb.tileId))) front = true;
                    if (!front) continue;
                    float d = reference.Valid ? Find.WorldGrid.ApproxDistanceInTiles(reference, new PlanetTile(t, surface)) : 0f;
                    if (d >= bestDistance) continue;
                    bestDistance = d;
                    best = new PlanetTile(t, surface);
                    if (!reference.Valid) break;
                }
                if (best.Valid)
                {
                    why = $"a tile on the border of two factions at war (tile {best.tileId}, {WorldOverlay.WarCount} wars; " +
                          (newest != null ? $"{bestDistance:F1} tiles from the newest battle marker, {battles.Count} in the window)" : "no battle marker in the window)");
                    return best;
                }
            }
            if (newest != null)
            {
                WorldDrawLayer_LWOverlayMarks.TryKindOf(newest, out BattleKind kind);
                why = $"the newest battle marker ({kind}, {(SimClock.TicksAbs - newest.ticksAbs) / (float)GenDate.TicksPerDay:F1} days old, tile {newest.tile.tileId}; {battles.Count} in the window; no front found)";
                return newest.tile;
            }
            WorldParty band = WorldParty.All.FirstOrDefault(x => x.kind == LWPartyDefOf.LW_WarBand && x.phase == PartyPhase.Outbound && x.Spawned && x.Tile.Valid && x.Tile.Layer == surface
                                                                 && x.GoalTile.Valid && x.GoalTile.Layer == surface);
            if (band != null)
            {
                why = $"a marching war band (tile {band.Tile.tileId}, to tile {band.GoalTile.tileId})";
                return band.Tile;
            }
            why = home != null ? "the colony (no battle in the window, no front between factions at war, no war band marching)" : "nothing: no colony either";
            return home != null ? home.Tile : PlanetTile.Invalid;
        }

        /// <summary>
        /// Where the trade routes shot looks: the colony when a drawn ribbon ends within <see cref="TradeShotTiles"/> tiles of it (the shot is "centred on the colony"), else the
        /// town at the nearer end of the drawn ribbon nearest the colony, else the colony. <paramref name="why"/> says which, for the log.
        /// </summary>
        private static PlanetTile TradeShotTarget(Map home, out string why)
        {
            PlanetLayer surface = Find.WorldGrid.Surface;
            var pairs = new List<KeyValuePair<long, float>>();
            int n = WorldDrawLayer_LWOverlayMarks.PickPairs(LivingWorldComponent.Instance, surface, pairs);
            PlanetTile best = PlanetTile.Invalid;
            float bestDistance = float.MaxValue;
            if (n > 0 && home != null)
                foreach (KeyValuePair<long, float> kv in pairs)
                {
                    Roads.SplitKey(kv.Key, out int ida, out int idb);
                    foreach (int id in new[] { ida, idb })
                    {
                        if (!(LivingWorldComponent.WorldObjectById(id) is Settlement s)) continue;
                        float d = Find.WorldGrid.ApproxDistanceInTiles(home.Tile, s.Tile);
                        if (d >= bestDistance) continue;
                        bestDistance = d;
                        best = s.Tile;
                    }
                }
            if (home != null && best.Valid && bestDistance <= TradeShotTiles)
            {
                why = $"the colony ({n} ribbons drawn, the nearest ends {bestDistance:F1} tiles away)";
                return home.Tile;
            }
            if (best.Valid)
            {
                why = $"the town nearest the colony on a ribbon ({bestDistance:F1} tiles from the colony; {n} ribbons drawn)";
                return best;
            }
            why = home != null ? $"the colony (no ribbons: {(n == 0 ? "no pair has traffic yet" : "the colony is missing")})" : "nothing: no colony either";
            return home != null ? home.Tile : PlanetTile.Invalid;
        }

        /// <summary>What the trade routes shot should show: the ribbons by width band, the busiest pair's traffic, the merchants' lines and the legend.</summary>
        private static void TradeSummary()
        {
            PlanetLayer surface = Find.WorldGrid.Surface;
            var marks = surface.GetLayer<WorldDrawLayer_LWOverlayMarks>();
            marks?.RegenerateNow();
            int segments = marks?.DrawLines(false, Tuning.T.overlayLineMaxSegments, LWPartyDefOf.LW_Merchants) ?? 0;
            int merchants = WorldParty.All.Count(p => p.kind == LWPartyDefOf.LW_Merchants && p.phase == PartyPhase.Outbound);
            RoadState st = LivingWorldComponent.Instance?.roadState;
            float most = 0f;
            if (st != null)
                foreach (float v in st.traffic.Values) most = Mathf.Max(most, v);
            string bands = marks == null ? "-" : $"thin {marks.WidthCounts[0]}, middle {marks.WidthCounts[1]}, wide {marks.WidthCounts[2]}";
            Log.Message($"[LivingWorld:ui] overlay {WorldOverlay.ModeLabel(WorldOverlayMode.Trade)}: usable={WorldOverlay.CannotUse(WorldOverlayMode.Trade) == null} legend={OverlayLegend.SwatchCount(WorldOverlayMode.Trade, null)} swatches, " +
                        $"{st?.traffic.Count ?? 0} pairs with traffic (busiest {most:F0}), {marks?.Pairs ?? 0} ribbons drawn ({bands}; {marks?.LastVerts ?? 0} vertices, regen {marks?.LastRegenMs ?? 0d:F2} ms), " +
                        $"{merchants} merchants marching, {segments} line segments, roads {(Roads.Active ? "on" : "off")}, legend box {OverlayLegend.BoxRect()}");
        }

        /// <summary>What the war fronts shot should show: the wars, the front bands the tint layer drew, the battle markers by kind and the war band lines (the party the tour showed earlier is a marching war band when there is one).</summary>
        private static void WarSummary(WorldDrawLayer_LWBorders tint)
        {
            PlanetLayer surface = Find.WorldGrid.Surface;
            var marks = surface.GetLayer<WorldDrawLayer_LWOverlayMarks>();
            marks?.RegenerateNow();
            int segments = marks?.DrawLines(false, Tuning.T.overlayLineMaxSegments) ?? 0;
            int bands = WorldParty.All.Count(p => p.kind == LWPartyDefOf.LW_WarBand && p.phase == PartyPhase.Outbound);
            string kinds = marks == null ? "-" : $"repelled {marks.KindCounts[(int)BattleKind.Repelled]}, plundered {marks.KindCounts[(int)BattleKind.Plundered]}, captured {marks.KindCounts[(int)BattleKind.Captured]}, razed {marks.KindCounts[(int)BattleKind.Razed]}";
            Log.Message($"[LivingWorld:ui] overlay {WorldOverlay.ModeLabel(WorldOverlayMode.WarFronts)}: usable={WorldOverlay.CannotUse(WorldOverlayMode.WarFronts) == null} legend={OverlayLegend.SwatchCount(WorldOverlayMode.WarFronts, null)} swatches, " +
                        $"{WorldOverlay.WarCount} wars, {tint?.LastWarEdges ?? 0} front edges on the tint layer ({tint?.LastVerts ?? 0} vertices, full regen {tint?.LastFullRegenMs ?? 0d:F1} ms, territory {(Territory.Ready ? "ready" : "off")}), " +
                        $"{marks?.Battles ?? 0} battle markers of the last {Tuning.T.overlayBattleDays} days ({kinds}), {bands} war bands marching, {segments} line segments, legend box {OverlayLegend.BoxRect()}");
        }

        /// <summary>
        /// Stone blocks for this many links, but no more than the colonists can carry (the caravan stays mobile, so the build gizmo is
        /// enabled in the shot). The temporary colonists' meals go: they are for the live tests and only weigh the caravan down.
        /// </summary>
        private static void GiveBlocksForLinks(List<Pawn> pawns, int links)
        {
            foreach (Pawn p in pawns) p.inventory.innerContainer.ClearAndDestroyContents();
            int left = Tuning.T.roadStoneBlocksPerEdge * links;
            float mass = ThingDefOf.BlocksGranite.BaseMass;
            foreach (Pawn p in pawns)
            {
                int n = Mathf.Min(left, Mathf.FloorToInt(MassUtility.FreeSpace(p) / mass));
                if (n <= 0) continue;
                RoadChecks.Give(p, ThingDefOf.BlocksGranite, n);
                left -= n;
            }
        }

        /// <summary>
        /// A route out of the colony to show: to the nearest friendly town not yet joined when one lies within <see cref="TownMaxLinks"/>
        /// links (the road then joins it), else a bare stretch of <see cref="BareLinks"/> links leading straight away from the colony
        /// (every step to the neighbour farthest from it: the first one that fits curls round the colony, under its icon and territory tint).
        /// </summary>
        private static List<int> RoadSite(PlanetLayer surface, Map home, out Settlement town)
        {
            town = null;
            var route = new List<int>();
            foreach (CompSettlementLife s in LivingWorldComponent.Instance.activeSettlements.OrderBy(x => Find.WorldGrid.ApproxDistanceInTiles(home.Tile, x.Settlement.Tile)).Take(12))
            {
                Faction f = s.Settlement.Faction;
                if (!s.Active || f.HostileTo(Faction.OfPlayer) || f.def.permanentEnemy || Roads.Connected(home, s.Settlement)) continue;
                if (!Roads.PlanRoute(home.Tile, s.Settlement.Tile, TownMaxLinks, route, out RouteReject _)) continue;
                town = s.Settlement;
                return route;
            }
            route.Add(home.Tile.tileId);
            var around = new List<PlanetTile>();
            while (route.Count <= BareLinks)
            {
                int last = route[route.Count - 1], next = -1;
                float farthest = -1f;
                surface.GetTileNeighbors(last, around);
                foreach (PlanetTile n in around)
                {
                    if (route.Contains(n.tileId) || !Roads.Buildable(surface, last, n.tileId) || Roads.RoadBetween(last, n.tileId) != null) continue;
                    float away = Find.WorldGrid.ApproxDistanceInTiles(home.Tile, n);
                    if (away <= farthest) continue;
                    farthest = away;
                    next = n.tileId;
                }
                if (next < 0) break;
                route.Add(next);
            }
            return route;
        }

        /// <summary>
        /// A road contract's offer as a player meets it: a pair of towns near the colony is made a candidate (busy, blocked, the payer able to pay the real price at
        /// the moment of the offer), offered through the real offer step, and its letter opened over the world view with the payer town selected. Needs no colonists.
        /// </summary>
        private static void RoadContractShot()
        {
            Find.WindowStack.TryRemove(typeof(FloatMenu), doCloseSound: false);
            Find.WorldSelector.ClearSelection();
            if (!RoadContracts.Active || RoadContracts.OpenContract() != null)
            {
                Log.Message("[LivingWorld:ui] road contract: off or one already open, step skipped");
                return;
            }
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            RoadChecks.ContractFixture fx = RoadChecks.FindContractPair(comp, distinctFactions: true, avoidTiles: null);
            if (fx == null)
            {
                Log.Message("[LivingWorld:ui] road contract: no fixture pair, step skipped");
                return;
            }
            tourContract = new RoadChecks.ContractRig(fx, controlled: false);
            tourContract.Block();
            RoadContracts.TestRange = 1000f;
            RoadContracts.TestOnlyPair = fx.pair;
            Faction payer = fx.payer.Settlement.Faction;
            tourContract.SetTreasury(payer, Mathf.Max(comp.ExistingStateFor(payer)?.treasury ?? 0f, 100000f));
            RoadContract rc = RoadContracts.Offer(comp, fx.pair, Find.TickManager.TicksGame);
            tourContract.RestoreTreasuries(); // nothing is escrowed: the payer's own silver is back at once
            if (rc == null)
            {
                Log.Message("[LivingWorld:ui] road contract: offer refused");
                return;
            }
            CameraJumper.TryShowWorld();
            CameraJumper.TryJump(fx.payer.Settlement);
            Find.WorldSelector.Select(fx.payer.Settlement, playSound: false);
            Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_RoadContract>().FirstOrDefault(l => l.contractId == rc.id)?.OpenLetter();
            Log.Message($"[LivingWorld:ui] road contract: {rc.payerName} pays {rc.amount} for {rc.payerTownName}-{rc.otherTownName} ({rc.gapEdges} links), tab line: {RoadContracts.TabLine(fx.payer.Settlement) ?? "none"}");
        }

        /// <summary>The contract step's offer dialog is closed, the offer declined (its record stays as an ended contract), and the world is put back as the step found it.</summary>
        private static void CleanUpRoadContract()
        {
            if (tourContract == null) return;
            try
            {
                // The offer is a Dialog_NodeTreeWithFactionInfo: TryRemove(typeof(...)) matches the exact type only and would leave it open over every shot after.
                Window offer = Find.WindowStack.WindowOfType<Dialog_NodeTree>();
                if (offer != null) Find.WindowStack.TryRemove(offer, doCloseSound: false);
                tourContract.Dispose();
            }
            catch (System.Exception e)
            {
                Log.Error($"[LivingWorld] ui tour road contract clean-up failed: {e}");
            }
            finally
            {
                tourContract = null;
            }
        }

        /// <summary>At the end of the tour: the road steps' caravan and links are taken away again, the links back to what they were.</summary>
        private static void CleanUpRoads()
        {
            try
            {
                Find.WindowStack.TryRemove(typeof(FloatMenu), doCloseSound: false);
                Find.WorldSelector.ClearSelection();
                RoadChecks.DisposeCaravan(roadCaravan);
                roadCaravan = null;
                for (int i = roadLinks.Count - 1; i >= 0; i--) Roads.RestoreLink(roadLinks[i].a, roadLinks[i].b, roadLinks[i].was);
                roadLinks.Clear();
            }
            catch (System.Exception e)
            {
                Log.Error($"[LivingWorld] ui tour road clean-up failed: {e}");
            }
        }

        private static bool Marching(WorldParty p)
        {
            PlanetTile goal = p.GoalTile;
            return p.Spawned && goal.Valid && goal != p.Tile;
        }

        private static float TilesToNearestSettlement(WorldParty p)
        {
            float best = float.MaxValue;
            foreach (Settlement s in Find.WorldObjects.Settlements)
                if (s.Tile.Layer == p.Tile.Layer) best = Mathf.Min(best, Find.WorldGrid.ApproxDistanceInTiles(p.Tile, s.Tile));
            return best;
        }
    }
}
