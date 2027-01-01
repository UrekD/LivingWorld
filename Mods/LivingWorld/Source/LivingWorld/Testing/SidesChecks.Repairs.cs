using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>Plan "side", the routes around the choice: merchants by name, on the road and by request; the raid the choice called for; gifts; the way by air and an order brought to the town; the numbers the dialogs name; renown; the buttons on the Wars page.</summary>
    internal static partial class SidesChecks
    {
        /// <summary>Each case is a war of its own between the pair of the first war, from a goodwill of 10 with both.</summary>
        private static void Repairs(LivingWorldComponent comp, Map home, FactionState sa, FactionState sb)
        {
            InWar(comp, sa.faction, sb.faction, "merchants", w => Merchants(comp, w, home, sa.faction, sb.faction, TownOf(sb, home)));
            InWar(comp, sa.faction, sb.faction, "raid after the step back", w => Raid(comp, w, sa.faction, sb.faction, () => Sides.StepBack(comp, w)));
            InWar(comp, sa.faction, sb.faction, "raid after the peace", w => Raid(comp, w, sa.faction, sb.faction, () => Diplomacy.EndWar(w, "Side fixture end")));
            InWar(comp, sa.faction, sb.faction, "gifts", w => Gifts(comp, w, sa.faction, sb.faction, TownOf(sb, home)));
            InWar(comp, sa.faction, sb.faction, "the way by air", w => Air(comp, w, sa.faction, sb.faction, TownOf(sa, home), TownOf(sb, home)));
            InWar(comp, sa.faction, sb.faction, "the numbers of the dialogs", w => Numbers(comp, w, sa.faction, sb.faction));
            InWar(comp, sa.faction, sb.faction, "renown", w => Renown(comp, w, sa.faction));
            Buttons();
        }

        /// <summary>The nearest open town of the people from which a caravan can walk to the home.</summary>
        private static Settlement TownOf(FactionState s, Map home) =>
            s.settlements.Select(x => x.Settlement).Where(x => x is { Spawned: true, HasMap: false } && x.Faction == s.faction && x.GetComponent<CompSettlementLife>() is { Active: true } life
                && Sickness.CanTrade(life, Commodities.Of(ThingDefOf.Steel), TradeAction.PlayerSells) && Find.WorldReachability.CanReach(x.Tile, home.Tile))
                .OrderBy(x => Find.WorldGrid.ApproxDistanceInTiles(x.Tile, home.Tile)).FirstOrDefault();

        private static void InWar(LivingWorldComponent comp, Faction a, Faction b, string what, System.Action<War> body)
        {
            ExactGoodwill(a, 10);
            ExactGoodwill(b, 10);
            War w = Diplomacy.DeclareWar(comp, a, b, "Side fixture " + what);
            try
            {
                if (Precondition(w != null && Sides.Qualifies(comp, w), what + ": a war that offers a side")) body(w);
            }
            catch (System.Exception e)
            {
                problems.Add($"side: {what} threw {e}");
            }
            finally
            {
                if (w is { Active: true }) Diplomacy.EndWar(w, "Side fixture end");
            }
        }

        /// <summary>A war of this people in which the colony stands on the other side, without a word to anyone; the caller takes it out of the list again.</summary>
        internal static War StandAgainst(LivingWorldComponent comp, Faction f)
        {
            Faction side = comp.factionStates.Select(s => s.faction).First(x => x is { IsPlayer: false } && x != f);
            var w = new War { id = int.MaxValue, factionA = side.loadID, factionB = f.loadID, nameA = side.Name, nameB = f.Name, startTicks = SimClock.Now, cause = "", causeKind = WarCauseKind.Ordinary, playerSide = side.loadID, playerSideSince = SimClock.Now };
            comp.wars.Add(w);
            return w;
        }

        /// <summary>The goodwill itself, without the quarter the game adds to a change.</summary>
        internal static void ExactGoodwill(Faction f, int goodwill)
        {
            Faction player = Faction.OfPlayer;
            player.RelationWith(f).baseGoodwill = f.RelationWith(player).baseGoodwill = goodwill;
            player.Notify_GoodwillSituationsChanged(f, false, null, null);
        }

        /// <summary>A merchant of the town with an order that is due: ten steel for twenty silver.</summary>
        private static Figure DueOrder(LivingWorldComponent comp, Faction f, Settlement town)
        {
            Pawn pawn = CommissionChecks.NewPawn(f);
            Find.WorldPawns.PassToWorld(pawn);
            Figure merchant = Figures.Register(pawn, FigureRole.Merchant, town);
            if (merchant == null) return null;
            merchant.commissionDef = ThingDefOf.Steel;
            merchant.commissionCount = 10;
            merchant.commissionPrice = 20;
            merchant.commissionDue = Find.TickManager.TicksGame - 1;
            merchant.commissionId = comp.NextId();
            merchant.commissionSummoned = FactionState.Never;
            return merchant;
        }

        private static void Forget(LivingWorldComponent comp, Figure merchant)
        {
            if (merchant == null) return;
            merchant.ClearCommission();
            comp.figures.Remove(merchant);
            Figures.ResetCache();
        }

        /// <summary>1. The enemy's merchants stay away on every road: already walking, named by an incident, asked for at the comms console, sent for an order.</summary>
        private static void Merchants(LivingWorldComponent comp, War w, Map home, Faction a, Faction b, Settlement townB)
        {
            if (!Precondition(townB != null, "merchants: a town of the enemy")) return;
            IncidentDef def = IncidentDefOf.TraderCaravanArrival;
            IncidentParms Named(bool forced)
            {
                IncidentParms p = StorytellerUtility.DefaultParmsNow(def.category, home);
                p.faction = b;
                p.forced = forced;
                return p;
            }
            var before = new HashSet<WorldParty>(WorldParty.All);
            Figure merchant = null;
            try
            {
                // An ally keeps its request option through the loss: only the side shuts it.
                ExactGoodwill(b, 100);
                IncidentParms carried = Named(forced: false);
                WorldParty road = Bridge.LaunchTraders(def, carried, home, townB);
                if (!Precondition(road is { Destroyed: false, phase: PartyPhase.Outbound } && road.deferredParms == carried, "merchants: a caravan of the enemy-to-be on the road")) return;
                Expect(Sides.Take(comp, w, a) && Sides.ShutTo(b) && !b.HostileTo(Faction.OfPlayer), $"merchants: the side of A with a B that is not hostile ({b.PlayerGoodwill})");
                string why = "LW_Sides_ShutReason".Translate(a.Name).Resolve();

                carried.forced = true; // as a requested caravan: it hands its request back to vanilla's queue when it cannot come
                int queued = Find.Storyteller.incidentQueue.Count, onMap = home.mapPawns.SpawnedPawnsInFaction(b).Count;
                Expect(!road.kind.Worker.ArrivedAtDestination(road), "merchants: the enemy's caravan on the road still came to trade");
                Expect(road.deferredParms == null && Find.Storyteller.incidentQueue.Count == queued, "merchants: the enemy's caravan handed its request to vanilla's queue");

                var known = new HashSet<WorldParty>(WorldParty.All);
                Expect(!def.Worker.TryExecute(Named(forced: false)), "merchants: an incident that names the enemy sent its merchants");
                Expect(!def.Worker.TryExecute(Named(forced: true)), "merchants: a forced incident that names the enemy brought its merchants");
                Expect(def.Worker is IncidentWorker_TraderCaravanArrival_LW live && !live.ExecuteNow(Named(forced: true)), "merchants: the arrival at the gate (ExecuteNow) went through");
                Expect(WorldParty.All.All(known.Contains) && home.mapPawns.SpawnedPawnsInFaction(b).Count == onMap, "merchants: new people of the enemy set out or stand on the map");

                Pawn negotiator = home.mapPawns.FreeColonistsSpawned.FirstOrDefault();
                if (Precondition(negotiator != null, "merchants: a colonist at the comms console"))
                {
                    var option = (DiaOption)Patch_FactionDialogMaker_RequestTraderOption.TargetMethod().Invoke(null, new object[] { home, b, negotiator });
                    Expect(option.disabled && option.disabledReason == why, $"merchants: the request option is {(option.disabled ? "off" : "on")}, reason '{option.disabledReason}'");
                }
                bool asked = false;
                RequestedTraders.Run(() => asked = true, b, townB, home); // vanilla's action charges the goodwill
                Expect(!asked, "merchants: a request made before the choice was charged after it");

                merchant = DueOrder(comp, b, townB);
                if (!Precondition(merchant != null, "merchants: a merchant of the enemy")) return;
                if (!Precondition(Commissions.CanCollect(merchant) && merchant.Available, "merchants: an order that is due")) return;
                Commissions.DailyCheck(comp);
                Expect(merchant.commissionSummoned == FactionState.Never && WorldParty.All.All(known.Contains), "merchants: the enemy's merchant was sent for the order");

                Diplomacy.EndWar(w, "Side fixture end");
                RequestedTraders.Run(() => asked = true, b, townB, home);
                Expect(asked, "merchants: a request after the war did nothing");
                foreach (WorldParty p in WorldParty.All.Where(p => !known.Contains(p)).ToList()) p.Disband();
                Commissions.DailyCheck(comp);
                Expect(merchant.commissionSummoned >= 0, "merchants: nobody was sent for the order after the war");
            }
            finally
            {
                Forget(comp, merchant);
                foreach (WorldParty p in WorldParty.All.Where(p => !before.Contains(p) && p.kind == LWPartyDefOf.LW_Merchants && p.Faction == b).ToList())
                {
                    p.deferredParms = null;
                    p.Disband();
                }
            }
        }

        /// <summary>2. The raid the choice called for goes with the side, pending or already with the storyteller; a vendetta with another cause stays.</summary>
        private static void Raid(LivingWorldComponent comp, War w, Faction a, Faction b, System.Action end)
        {
            var kept = comp.revenge.ToList();
            WorldDanger danger = LivingWorldMod.Settings.worldDanger;
            var queue = (List<QueuedIncident>)HarmonyLib.AccessTools.Field(typeof(IncidentQueue), "queuedIncidents").GetValue(Find.Storyteller.incidentQueue);
            var raid = new QueuedIncident(new FiringIncident(IncidentDefOf.RaidEnemy, null, new IncidentParms { target = Neighbourhood.Home, faction = b, questTag = Revenge.QuestTag }), Find.TickManager.TicksGame + GenDate.TicksPerDay);
            try
            {
                LivingWorldMod.Settings.worldDanger = WorldDanger.Standard;
                comp.revenge.Clear();
                ExactGoodwill(b, -60);
                if (!Precondition(!b.HostileTo(Faction.OfPlayer) && Revenge.CanSchedule(b), "raid: an enemy at -60 that may send one")) return;
                Expect(Sides.Take(comp, w, a) && b.HostileTo(Faction.OfPlayer), $"raid: the loss did not make the enemy hostile ({b.PlayerGoodwill})");
                PendingRevenge sent = comp.revenge.Find(r => r.factionId == b.loadID);
                if (!Precondition(sent != null, "raid: the choice called for one")) return;
                ChronicleEntry took = comp.chronicle.entries.FindLast(e => e.def == LWChronicleDefOf.LW_PlayerTookSide);
                WhyDraft why = Why.Begin();
                Revenge.Explain(why, sent, led: false);
                Expect(took != null && why.Facts.FirstOrDefault() is { kind: WhyKind.Cause } reason && reason.a == took.id, "raid: its Why? does not begin with the side the colony took");
                sent.queued = true; // handed to the storyteller
                queue.Add(raid);
                var other = new PendingRevenge { factionId = b.loadID, homeId = sent.homeId, fireTicks = sent.fireTicks, causeId = w.chronicleId + 1000000 };
                comp.revenge.Add(other);
                end();
                Expect(Sides.Current(comp) == null && !comp.revenge.Contains(sent), "raid: the enemy's raid for the side is still pending");
                Expect(!queue.Contains(raid), "raid: the enemy's raid for the side is still in the storyteller's queue");
                Expect(comp.revenge.Contains(other), "raid: a vendetta with another cause went too");
            }
            finally
            {
                LivingWorldMod.Settings.worldDanger = danger;
                comp.revenge.Clear();
                comp.revenge.AddRange(kept);
                queue.Remove(raid);
            }
        }

        /// <summary>A colonist who can talk: a random one may have no social skill, and then neither trade nor gifts are offered.</summary>
        private static Pawn Talker()
        {
            for (int i = 0; i < 30; i++)
            {
                Pawn p = RoadChecks.TempColonist();
                if (p == null) return null;
                if (!p.skills.GetSkill(SkillDefOf.Social).TotallyDisabled && !StatDefOf.TradePriceImprovement.Worker.IsDisabledFor(p)) return p;
                p.Discard(silentlyRemoveReferences: true);
            }
            return null;
        }

        /// <summary>3. Gifts pass at the shut town, hostile or not: the caravan's command is there, trade is not, and the dialog opens without the game's warning.</summary>
        private static void Gifts(LivingWorldComponent comp, War w, Faction a, Faction b, Settlement townB)
        {
            Pawn talker = Talker();
            if (!Precondition(townB != null && talker != null, "gifts: a town of the enemy and a colonist who can talk")) return;
            string trade = "CommandTrade".Translate(), gift = "CommandOfferGifts".Translate();
            Caravan caravan = null;
            try
            {
                caravan = RoadChecks.MakeCaravan(townB.Tile, talker);
                List<string> Commands() => townB.GetCaravanGizmos(caravan).OfType<Command>().Select(c => c.defaultLabel).ToList();
                if (!Precondition(Commands().Contains(trade), "gifts: the caravan trades at the town before the choice")) return;
                Expect(!CaravanArrivalAction_OfferGifts.CanOfferGiftsTo(caravan, townB).Accepted, "gifts: the gift command stands beside trade at a town that is not shut");
                Expect(Sides.Take(comp, w, a) && !b.HostileTo(Faction.OfPlayer), "gifts: the side of A with a B that is not hostile");
                foreach (bool hostile in new[] { false, true })
                {
                    if (hostile) ExactGoodwill(b, -80);
                    string at = hostile ? "a hostile enemy" : "an enemy that is not hostile";
                    Expect(b.HostileTo(Faction.OfPlayer) == hostile && Sides.ShutTo(b), "gifts: the fixture's relation with " + at);
                    List<string> commands = Commands();
                    Expect(commands.Contains(gift) && !commands.Contains(trade), $"gifts: the caravan's commands at {at}: {string.Join(", ", commands)}");
                    Expect(CaravanArrivalAction_OfferGifts.CanOfferGiftsTo(caravan, townB).Accepted, "gifts: the way there is closed at " + at);
                    Expect(!CaravanArrivalAction_Trade.CanTradeWith(caravan, townB).Accepted, "gifts: trade is open at " + at);
                    int Warned() => Log.Messages.Where(m => m.text.Contains("not willing to trade now")).Sum(m => m.repeats);
                    int warned = Warned();
                    _ = new Dialog_Trade(talker, townB, giftsOnly: true);
                    Expect(Warned() == warned && TradeSession.giftMode && !Sides.Gifting, "gifts: the gift dialog warned at " + at);
                    TradeSession.Close();
                }
            }
            finally
            {
                if (caravan != null) RoadChecks.DisposeCaravan(caravan);
            }
        }

        /// <summary>4. No visit by pod or shuttle, no trade from there, and no order handed over at the shut town.</summary>
        private static void Air(LivingWorldComponent comp, War w, Faction a, Faction b, Settlement townA, Settlement townB)
        {
            Pawn passenger = RoadChecks.TempColonist(), carrier = Talker();
            if (!Precondition(townA != null && townB != null && passenger != null && carrier != null, "air: a town of both and two colonists")) return;
            Caravan caravan = null;
            Figure merchant = null;
            var pod = new ActiveTransporterInfo();
            try
            {
                pod.innerContainer.TryAdd(passenger);
                var pods = new List<IThingHolder> { pod };
                caravan = RoadChecks.MakeCaravan(townB.Tile, carrier);
                CommissionChecks.GiveGoods(caravan, ThingDefOf.Steel, 10);
                merchant = DueOrder(comp, b, townB);
                if (!Precondition(TransportersArrivalAction_VisitSettlement.CanVisit(pods, townB).Accepted && merchant != null && Commissions.WhyNotAtTown(merchant, townB, caravan) == null
                    && Commissions.TownHandoverOpen(merchant, ThingDefOf.Steel, out _, out _), "air: the town takes the pod and the order before the choice")) return;
                Expect(Sides.Take(comp, w, a) && !b.HostileTo(Faction.OfPlayer), "air: the side of A with a B that is not hostile");
                string why = "LW_Sides_ShutReason".Translate(a.Name).Resolve();
                FloatMenuAcceptanceReport visit = TransportersArrivalAction_VisitSettlement.CanVisit(pods, townB), trade = TransportersArrivalAction_Trade.CanTradeWith(pods, townB);
                Expect(!visit.Accepted && visit.FailReason == why, $"air: a visit by pod: {visit.Accepted} '{visit.FailReason}'");
                Expect(!trade.Accepted, "air: trade by pod is open");
                Expect(!new TransportersArrivalAction_VisitSettlement(townB, "MessageShuttleArrived").StillValid(pods, townB.Tile).Accepted, "air: a shuttle already on the way still visits");
                Expect(TransportersArrivalAction_VisitSettlement.CanVisit(pods, townA).Accepted, "air: the side's town is shut");
                Expect(Commissions.WhyNotAtTown(merchant, townB, caravan) == why, "air: the order's hand-over at the shut town: " + Commissions.WhyNotAtTown(merchant, townB, caravan));
                Expect(!Commissions.TownHandoverOpen(merchant, ThingDefOf.Steel, out _, out _), "air: the order's letter still names the way by caravan");
                Expect(!Commissions.DeliverAtTown(merchant.id, merchant.commissionId, caravan, townB) && merchant.commissionDef == ThingDefOf.Steel, "air: the order was delivered at the shut town");
                Diplomacy.EndWar(w, "Side fixture end");
                Expect(Commissions.WhyNotAtTown(merchant, townB, caravan) == null && TransportersArrivalAction_VisitSettlement.CanVisit(pods, townB).Accepted, "air: the town stays shut after the war");
            }
            finally
            {
                Forget(comp, merchant);
                pod.innerContainer.ClearAndDestroyContents();
                if (caravan != null) RoadChecks.DisposeCaravan(caravan);
            }
        }

        private static int rowWar = -1, rowMerchant = -1;

        /// <summary>Open matters and the hand-over at the town say the same of an order: over the save the colony stands against its people, who are not hostile.</summary>
        private static void StageRow()
        {
            var comp = LivingWorldComponent.Instance;
            Map home = Neighbourhood.Home;
            try
            {
                Sides.TestRange = float.PositiveInfinity;
                var (sa, sb) = home == null ? default : Pair(comp, home, new HashSet<int>(), evenHostile: true); // the cases before leave few peoples at peace in a world without DLC
                Settlement townB = sb == null ? null : TownOf(sb, home);
                if (!Precondition(townB != null, "row: two diplomatic peoples without a war between them, the enemy with an open town")) return;
                ExactGoodwill(sa.faction, 10);
                ExactGoodwill(sb.faction, 60);
                War w = Diplomacy.DeclareWar(comp, sa.faction, sb.faction, "Side fixture the order's row");
                Figure merchant = w == null ? null : DueOrder(comp, sb.faction, townB);
                if (!Precondition(merchant != null, "row: a war and an order that is due")) return;
                (rowWar, rowMerchant) = (w.id, merchant.id);
                comp.aidRequests.Add(new AidRequest
                {
                    id = comp.NextId(), settlementId = townB.ID, settlementName = townB.Label, issuerFactionId = sb.factionId,
                    commodity = Commodities.Of(ThingDefOf.Steel), wanted = 500, deadlineTicks = SimClock.Now + 15 * GenDate.TicksPerDay
                });
                RowAgrees(merchant, townB, shut: false, "before the choice");
                Expect(Sides.Take(comp, w, sa.faction) && !sb.faction.HostileTo(Faction.OfPlayer) && sb.faction.PlayerGoodwill >= -10, "row: the side of A with a B that is not hostile");
                RowAgrees(merchant, townB, shut: true, "with the side taken");
            }
            catch (System.Exception e) { problems.Add("side: row, staged, threw " + e); }
            finally { Sides.TestRange = null; }
        }

        private static void ReloadedRow()
        {
            var comp = LivingWorldComponent.Instance;
            War w = comp.wars.Find(x => x.id == rowWar);
            Figure merchant = Figures.ById(rowMerchant);
            ChoiceLetter_Commission letter = null;
            try
            {
                Settlement townB = LivingWorldComponent.WorldObjectById(merchant?.homeId ?? -1) as Settlement;
                if (!Precondition(Sides.Standing(w) && townB != null && merchant.commissionDef == ThingDefOf.Steel, "row: the side and the order after the reload")) return;
                RowAgrees(merchant, townB, shut: true, "after the reload");
                letter = new ChoiceLetter_Commission { delivery = true, figureId = merchant.id, thing = merchant.commissionDef, count = merchant.commissionCount, price = merchant.commissionPrice, orderId = merchant.commissionId };
                Find.LetterStack.LettersListForReading.Add(letter);
                CommissionChecks.While(merchant, Neighbourhood.Home, () =>
                    Expect(OpenMatters.RouteFor(merchant, townB) == OpenMatters.Collection.Letter, $"row: with the merchant's letter at hand and their town shut the row names {OpenMatters.RouteFor(merchant, townB)}"));
                Expect(OpenMatters.RouteFor(merchant, townB) == OpenMatters.Collection.Shut, $"row: with the merchant gone and their town shut the row names {OpenMatters.RouteFor(merchant, townB)}");
                Find.LetterStack.LettersListForReading.Remove(letter);
                Expect(Sides.StepBack(comp, w), "row: stepping back was refused");
                RowAgrees(merchant, townB, shut: false, "after the step back");
            }
            catch (System.Exception e) { problems.Add("side: row, reloaded, threw " + e); }
            finally
            {
                if (letter != null) Find.LetterStack.LettersListForReading.Remove(letter);
                Forget(comp, merchant);
                if (w is { Active: true }) Diplomacy.EndWar(w, "Side fixture end");
            }
        }

        /// <summary>A caravan with the goods stands at the town: the row sends the player there exactly when the order can be handed over, and else gives the hand-over's reason.</summary>
        private static void RowAgrees(Figure merchant, Settlement town, bool shut, string when)
        {
            AidRequest aid = AidRequests.ActiveFor(town.ID);
            if (Precondition(aid != null, "row: the open plea " + when))
            {
                OrderView view = OrderView.From(aid, SimClock.Now);
                var (what, due) = view.Row();
                string terms = view.Terms();
                Expect(shut
                    ? !what.Contains("pays its market price") && due.Contains("closed") && due.Contains("gifts") && due.Contains("traders")
                        && terms.Contains("closed") && !terms.Contains("Sell to the town")
                    : what.Contains("pays its market price") && due.Contains("sell to the town") && terms.Contains("Sell to the town"),
                    $"row: {when} the plea says '{what} / {due}', '{terms}'");
            }
            Pawn carrier = Talker();
            if (!Precondition(carrier != null, "row: a colonist who can talk")) return;
            Caravan caravan = null;
            try
            {
                caravan = RoadChecks.MakeCaravan(town.Tile, carrier);
                CommissionChecks.GiveGoods(caravan, ThingDefOf.Steel, 10);
                string refused = Commissions.WhyNotAtTown(merchant, town, caravan), row = OrderView.From(merchant, Find.TickManager.TicksGame, false).Row().due;
                OpenMatters.Collection route = OpenMatters.RouteFor(merchant, town);
                Expect(refused == (shut ? Sides.ShutReason(town) : null), $"row: {when} the hand-over says '{refused}'");
                Expect((route == OpenMatters.Collection.Town) == !shut && (!shut || refused != null && row.Contains(refused)), $"row: {when} the row names {route}, '{row}', the hand-over says '{refused}'");
            }
            finally
            {
                if (caravan != null) RoadChecks.DisposeCaravan(caravan);
            }
        }

        /// <summary>5. The dialogs name what the click does: the clamp at 100, the quarter toward the natural goodwill, a hostile enemy at the step back; no side while a quest holds the goodwill.</summary>
        private static void Numbers(LivingWorldComponent comp, War w, Faction a, Faction b)
        {
            LivingWorldTuningDef t = Tuning.T;
            Quest quest = Quest.MakeRaw();
            var part = new QuestPart_FactionGoodwillLocked { faction1 = a, faction2 = Faction.OfPlayer };
            HarmonyLib.AccessTools.Field(typeof(QuestPartActivable), "state").SetValue(part, QuestPartState.Enabled);
            quest.AddPart(part);
            quest.SetInitiallyAccepted();
            Find.QuestManager.Add(quest);
            try
            {
                if (Precondition(QuestUtility.IsGoodwillLockedByQuest(a, Faction.OfPlayer), "numbers: a quest that holds A's goodwill"))
                {
                    int held = a.PlayerGoodwill;
                    Expect(!Sides.Qualifies(comp, w) && !Sides.Take(comp, w, a) && w.playerSide < 0, "numbers: a side is offered while a quest holds the goodwill");
                    Expect(Sides.After(a, -t.sideBackGoodwill) == held, $"numbers: a held goodwill of {held} is said to become {Sides.After(a, -t.sideBackGoodwill)}");
                }
            }
            finally { Find.QuestManager.Remove(quest); }

            ExactGoodwill(a, 95);
            ExactGoodwill(b, -60);
            string ask = Sides.AskText(a, b);
            int aBefore = a.PlayerGoodwill, bBefore = b.PlayerGoodwill;
            Expect(Sides.Take(comp, w, a), "numbers: the side was refused");
            Expect(ask.Contains($"+{a.PlayerGoodwill - aBefore} with {a.Name} ({a.PlayerGoodwill} after)"), $"numbers: the ask against the gain {aBefore} -> {a.PlayerGoodwill}: {ask}");
            Expect(ask.Contains($"-{bBefore - b.PlayerGoodwill} with {b.Name} ({b.PlayerGoodwill} after, hostile)") && b.HostileTo(Faction.OfPlayer), $"numbers: the ask against the loss {bBefore} -> {b.PlayerGoodwill}: {ask}");

            string open = "LW_Sides_StepBackOpen".Translate(b.Name.Named("ENEMY")).Resolve(), shut = "LW_Sides_StepBackHostile".Translate(b.Name.Named("ENEMY")).Resolve();
            string hostile = Sides.StepBackText(comp, w);
            Expect(hostile.Contains(shut) && !hostile.Contains(open), "numbers: the step back promises the towns of a hostile enemy: " + hostile);
            ExactGoodwill(b, 0);
            string back = Sides.StepBackText(comp, w);
            Expect(!b.HostileTo(Faction.OfPlayer) && back.Contains(open) && !back.Contains(shut), "numbers: the step back at an enemy that is not hostile: " + back);
            aBefore = a.PlayerGoodwill;
            Expect(Sides.StepBack(comp, w), "numbers: the step back was refused");
            Expect(back.Contains($"-{aBefore - a.PlayerGoodwill} with {a.Name} ({a.PlayerGoodwill} after)"), $"numbers: the step back's dialog against {aBefore} -> {a.PlayerGoodwill}: {back}");
        }

        /// <summary>6. A side is a choice, not a deed: taking one and stepping back is told in the chronicle and earns no renown.</summary>
        private static void Renown(LivingWorldComponent comp, War w, Faction a)
        {
            int before = comp.chronicle.RenownScore(), written = comp.chronicle.Count;
            Expect(Sides.Take(comp, w, a) && Sides.StepBack(comp, w), "renown: the side was refused");
            Expect(comp.chronicle.Count >= written + 2 && comp.chronicle.RenownScore() == before, $"renown: {before} -> {comp.chronicle.RenownScore()} for a side taken and left, {comp.chronicle.Count - written} entries");
        }

        /// <summary>7. The buttons of a card on the Wars page, at every width: clear of the names, the metadata, the bar and each other.</summary>
        private static void Buttons()
        {
            for (float width = 700f; width <= 1300f; width += 1f)
                foreach (bool standing in new[] { false, true })
                foreach (bool why in new[] { false, true })
                {
                    var inner = new Rect(6f, 6f, width, 60f);
                    var (focus, back, bar) = Page_Wars.RowPlaces(inner, standing);
                    var names = new Rect(inner.x, inner.y, 552f, 22f);
                    var metadata = new Rect(inner.x, inner.y + 26f, Page_Wars.MetadataWidth(width, standing) - (why ? Dialog_Why.ButtonWidth + 4f : 0f), 28f);
                    var taken = new List<Rect> { names, metadata, bar, focus };
                    if (back is Rect b) taken.Add(b);
                    if (why) taken.Add(Page_Wars.WhyPlace(inner, standing));
                    bool clear = back.HasValue == standing && focus == Page_Wars.RowPlaces(inner, !standing).focus /* one column on every card */ && taken.All(r => r.xMin >= inner.xMin && r.xMax <= inner.xMax);
                    for (int i = 0; i < taken.Count; i++)
                        for (int j = Mathf.Max(i + 1, 3); j < taken.Count; j++)
                            clear &= !taken[i].Overlaps(taken[j]);
                    if (clear) continue;
                    Expect(false, $"the Wars page at a card of {width}, {(standing ? "standing" : "no side")}, {(why ? "with" : "without")} a Why?: {string.Join(" ", taken)}");
                    return;
                }
            Expect(true, "");
        }
    }
}
