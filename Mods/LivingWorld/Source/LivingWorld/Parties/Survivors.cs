using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI;
using Verse.AI.Group;

namespace LivingWorld
{
    internal enum SurvivorAnswer : byte { None, Taken, Fed, Refused }

    /// <summary>Known people of a fallen town, and the ordinary party that carries them to the colony.</summary>
    public static class Survivors
    {
        internal const string EventName = "LW_SurvivorsSent";
        private const string PartyName = "LW_Survivors";
        private const int MaxKnown = 2, MaxOthers = 2;
        private const int CooldownTicks = 15 * GenDate.TicksPerDay;
        private const float MaxReach = 40f;

        internal static bool Enabled => LivingWorldMod.Settings is { } s && s.figures && s.worldParties
            && !SimClock.InHistory && !LivingWorldMod.PreparingForRemoval
            && LivingWorldComponent.Instance is { } component && !component.preparedForRemoval;
        internal static bool Is(WorldParty p) => p?.kind?.defName == PartyName;
        private static bool FeatureOff => LivingWorldMod.Settings is { } s && (!s.figures || !s.worldParties);
        internal static bool LastLaunchSucceeded { get; private set; }

        private static IEnumerable<ChronicleEntry> Entries(LivingWorldComponent comp)
        {
            if (comp?.chronicle?.entries == null) yield break;
            foreach (ChronicleEntry e in comp.chronicle.entries)
                if (e?.defName == EventName) yield return e;
        }

        internal static ChronicleEntry ById(int id)
        {
            if (id < 0) return null;
            ChronicleEntry e = LivingWorldComponent.Instance?.chronicle?.Get(id);
            return e?.defName == EventName ? e : null;
        }

        internal static ChronicleEntry ForParty(WorldParty p) => p == null ? null : ById(p.recordId);

        private static bool CanLaunch(LivingWorldComponent comp)
        {
            if (comp.survivorParty is { Destroyed: false }) return false;
            bool any = false;
            int last = -1;
            foreach (ChronicleEntry e in Entries(comp))
            {
                any = true;
                last = Math.Max(last, e.ticksAbs);
            }
            return !any || SimClock.TicksAbs - last >= CooldownTicks;
        }

        internal static void Notify_SettlementFell(Settlement town, Faction attacker, Faction people, bool razed,
            IEnumerable<int> knownIds = null, bool silent = false, bool meals = false)
        {
            LastLaunchSucceeded = false;
            WorldParty party = null;
            List<Pawn> selected = null;
            try
            {
                if (SimClock.InHistory || LivingWorldMod.PreparingForRemoval || Current.ProgramState != ProgramState.Playing) return;
                LivingWorldComponent comp = LivingWorldComponent.Instance;
                if (comp == null || comp.preparedForRemoval || !Enabled || town == null || !silent && attacker == null || people == null
                    || attacker?.IsPlayer == true || people.IsPlayer || !town.Tile.Valid) return;
                if (LWPartyDefOf.LW_Survivors == null || LWChronicleDefOf.LW_SurvivorsSent == null || LWArrivalDefOf.LW_ArrivalHold == null) return;
                Map home = Neighbourhood.Home;
                if (home?.Parent is not Settlement colony || colony.Faction?.IsPlayer != true || !home.Tile.Valid) return;
                if (Roads.Hostile(comp, people, Faction.OfPlayer)) return;
                if (Find.WorldGrid.ApproxDistanceInTiles(home.Tile, town.Tile) > Neighbourhood.RadiusNoStore(home.Tile, MaxReach)) return;
                if (!Find.WorldReachability.CanReach(town.Tile, home.Tile) || !CanLaunch(comp)) return;
                List<Figure> known = knownIds == null ? KnownPeople(town, people) : KnownPeople(town, knownIds, people);
                if (known.Count == 0 || !PartyBudget.CanLaunchNpc(LWPartyDefOf.LW_Survivors)) return;

                // The draw is after every gate: history and a refused launch leave the random sequence alone.
                selected = known.Select(f => f.pawn).ToList();
                MakeOthers(people, Rand.Range(0, MaxOthers + 1), selected);
                List<Pawn> others = selected.Skip(known.Count).ToList();
                party = WorldParty.Launch(LWPartyDefOf.LW_Survivors, people, town, home.Parent,
                    tile: null, beforeSpawn: q => { party = q; });
                if (party == null) throw new InvalidOperationException("the survivor party was not made");
                if (!BoardPassengers(party, known, others))
                {
                    AbortLaunch(party, selected);
                    return;
                }
                ChronicleEventDef def = LWChronicleDefOf.LW_SurvivorsSent;
                string fall = (razed ? "LW_Survivors_Razed" : "LW_Survivors_Captured").Translate().Resolve();
                string text = silent
                    ? "LW_Silent_Survivors".Translate(town.Label.Named("TOWN"), selected.Count.Named("COUNT")).Resolve()
                    : def.text.Formatted(attacker.Name.Named("ATTACKER"), fall.Named("FALL"), town.Label.Named("TOWN"),
                        selected.Count.Named("COUNT")).Resolve();
                ChronicleEntry entry = comp.chronicle.Record(def, text, attacker, people, town, town.Tile, true, true, -1);
                if (entry == null)
                {
                    AbortLaunch(party, selected);
                    return;
                }
                entry.figures = known.Select(f => f.id).ToList();
                foreach (Figure f in known)
                {
                    // The kin rule has already moved a parent on: until the journey ends, they are of the fallen town.
                    f.waitingFrom = PlanetTile.Invalid;
                    f.homeId = town.ID;
                    f.homeName = town.Label;
                }
                party.recordId = entry.id;
                party.greySurvivors = meals && selected.Count >= 3;
                LastLaunchSucceeded = true;
            }
            catch (Exception ex)
            {
                if (party != null) AbortLaunch(party, selected);
                else RestoreUnregistered(selected);
                LWLog.ErrorOnce("survivors: " + ex, 0x53555246);
            }
        }

        /// <summary>Ids are captured before the fall hooks move or kill figures; the launch still checks that they are alive and free.</summary>
        internal static List<int> SnapshotKnown(Settlement town, Faction people)
        {
            try { return KnownPeople(town, people, int.MaxValue).Select(f => f.id).ToList(); }
            catch (Exception ex)
            {
                LWLog.Warning($"survivor snapshot: {ex.GetBaseException().Message}");
                return new List<int>();
            }
        }

        private static List<Figure> KnownPeople(Settlement town, Faction people, int? cap = null)
        {
            int limit = cap ?? MaxKnown;
            var known = new List<Figure>();
            if (limit <= 0) return known;
            foreach (Figure f in LivingWorldComponent.Instance.figures)
            {
                if (f == null || f.id < 0 || f.homeId != town.ID || f.factionId != people.loadID || !KnownByColony(f) || !FreeForSurvivor(f)) continue;
                known.Add(f);
            }
            return OrderKnown(known, limit);
        }

        private static List<Figure> KnownPeople(Settlement town, IEnumerable<int> ids, Faction people)
        {
            var wanted = new HashSet<int>(ids);
            var known = new List<Figure>();
            foreach (Figure f in LivingWorldComponent.Instance.figures)
            {
                if (f == null || f.id < 0 || !wanted.Contains(f.id)
                    || f.factionId != people.loadID || !KnownByColony(f) || !FreeForSurvivor(f)) continue;
                known.Add(f);
            }
            return OrderKnown(known, MaxKnown);
        }

        private static List<Figure> OrderKnown(IEnumerable<Figure> known, int limit) => known
            .OrderBy(f => f.role == FigureRole.Kin ? 0 : f.role == FigureRole.Freed ? 1 : 2)
            .ThenByDescending(f => f.Traded)
            .ThenBy(f => f.id)
            .Take(limit)
            .ToList();

        private static bool KnownByColony(Figure f)
        {
            if (f.role == FigureRole.Warlord || f.FeudOpen || Riders.Riding(f)) return false;
            if (f.role == FigureRole.Kin) return KnownKin(f);
            if (f.role == FigureRole.Freed) return true;
            if (f.role == FigureRole.Escaped || f.treated == Treatment.Badly) return false; // the last door they would knock at
            return f.visits > 0 || f.firstColonyVisitAbs >= 0 || f.lastColonyVisitAbs >= 0
                || f.Traded > 0;
        }

        private static bool KnownKin(Figure f)
        {
            if (f.kinOfId < 0) return false;
            Pawn child = Invitations.KnownChild(f.kinOfId);
            return child != null && !child.Dead && !child.Destroyed && !child.Discarded && child.Faction == Faction.OfPlayer
                && !child.IsPrisoner && !child.IsSlave;
        }

        private static bool FreeForSurvivor(Figure f)
        {
            Pawn pawn = f?.pawn;
            if (f == null || !f.Alive || pawn == null || pawn.Destroyed || !f.Available || Couriers.Reserved(pawn)) return false;
            // The house retires an heir who disappears from world pawns during the journey.
            if (f.role == FigureRole.Heir || pawn.holdingOwner != null || pawn.GetLord() != null || pawn.Faction?.leader == pawn) return false;
            if (pawn.IsPrisoner || pawn.IsSlave || Invitations.InKidnapCustody(pawn) || pawn.IsBorrowedByAnyFaction()) return false;
            return Invitations.Current?.figureId != f.id && !Invitations.QuestReserved(pawn);
        }

        private static void MakeOthers(Faction people, int count, List<Pawn> destination)
        {
            for (int i = 0; i < count; i++)
            {
                PawnKindDef kind = people.def.basicMemberKind ?? people.RandomPawnKind();
                Pawn pawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(kind, people,
                    PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true, canGeneratePawnRelations: false));
                if (pawn == null || !pawn.RaceProps.Humanlike || pawn.Faction != people)
                {
                    if (pawn != null) pawn.Destroy(DestroyMode.Vanish);
                    continue;
                }
                destination.Add(pawn);
            }
        }

        private static bool BoardPassengers(WorldParty party, IEnumerable<Figure> known, IEnumerable<Pawn> others)
        {
            foreach (Figure f in known)
                if (!BoardPassenger(party, f.pawn)) return false;
            foreach (Pawn pawn in others)
                if (!BoardPassenger(party, pawn)) return false;
            return true;
        }

        private static bool BoardPassenger(WorldParty party, Pawn pawn)
        {
            if (pawn == null) return false;
            try
            {
                if (Find.WorldPawns.Contains(pawn)) Find.WorldPawns.RemovePawn(pawn);
                return party.Board(pawn);
            }
            catch (Exception ex)
            {
                LWLog.Warning($"survivor boarding {pawn.thingIDNumber}: {ex.GetBaseException().Message}");
                return false;
            }
        }

        private static void AbortLaunch(WorldParty party, IEnumerable<Pawn> selected)
        {
            if (party != null)
            {
                try { party.Disband(); }
                catch (Exception ex) { LWLog.Warning($"survivor abort: {ex.GetBaseException().Message}"); }
            }
            RestoreUnregistered(selected);
        }

        /// <summary>After a survivor party is gone, drop the KeepForever flags. Living figures remain protected by Figures.ShouldKeep.</summary>
        internal static void ClearKeptPassengers(IEnumerable<Pawn> passengers)
        {
            WorldPawns world = Find.WorldPawns;
            if (world?.ForcefullyKeptPawns == null || passengers == null) return;
            foreach (Pawn pawn in passengers)
                if (pawn != null) world.ForcefullyKeptPawns.Remove(pawn);
        }

        private static void RestoreUnregistered(IEnumerable<Pawn> selected)
        {
            if (selected == null) return;
            foreach (Pawn pawn in selected)
            {
                if (pawn == null || pawn.Spawned || pawn.Dead || pawn.Discarded || pawn.holdingOwner != null || Find.WorldPawns.Contains(pawn)) continue;
                try { Find.WorldPawns.PassToWorld(pawn, PawnDiscardDecideMode.KeepForever); }
                catch (Exception ex) { LWLog.Warning($"survivor restore: {ex.GetBaseException().Message}"); }
            }
        }

        internal static Map DoorMap(WorldParty p)
        {
            if (p?.Destination is not MapParent parent || parent.Map is not { } map
                || !Find.Maps.Contains(map) || map.Disposed || !map.IsPlayerHome || p.Tile != parent.Tile) return null;
            return map;
        }

        /// <summary>What a group at the colony's door waits for and how long; null when it does not wait there.</summary>
        internal static string DoorLine(WorldParty p) => p.holdState == ArrivalHold.Waiting && DoorMap(p) is { } map
            ? "LW_Survivors_InspectDoor".Translate((map.Parent?.Label ?? "?").Named("COLONY"),
                Math.Max(0, p.holdUntilTick - Find.TickManager.TicksGame).ToStringTicksToPeriod(allowSeconds: false).Named("LEFT")).Resolve().CapitalizeFirst()
            : null;

        internal static bool CanChoose(WorldParty p) => p != null && p.Spawned && !p.Destroyed && p.holdState == ArrivalHold.Waiting
            && Enabled && ForParty(p) != null && DoorMap(p) != null;

        internal static string TakeChoice(WorldParty p, ChronicleEntry e)
        {
            var names = new List<string>();
            if (p != null && e?.figures != null)
                foreach (Pawn pawn in p.Passengers)
                {
                    Figure f = Figures.Of(pawn);
                    if (f != null && e.figures.Contains(f.id)) names.Add(f.name ?? pawn.LabelShort);
                }
            string namesText = names.Count == 0 ? "?" : string.Join(", ", names);
            return "LW_Survivors_Take".Translate(namesText.Named("NAMES")).Resolve();
        }

        internal static string FeedChoice(WorldParty p) =>
            "LW_Survivors_Feed".Translate(CountLabel.Of("LW_Survivors_Meals", p == null ? 0 : p.Passengers.Count()).Named("COUNT")).Resolve();

        internal static void AtDoor(WorldParty p, ChronicleEntry e, Map map)
        {
            if (!Enabled)
            {
                TurnBackOff(p, e);
                return;
            }
            int now = Find.TickManager.TicksGame;
            if (p.holdState != ArrivalHold.Waiting || p.holdUntilTick < 0)
            {
                GreyHosts.AtDoor(p, e);
                p.holdState = ArrivalHold.Waiting;
                p.holdUntilTick = now + ArrivalHolds.WaitTicks;
                p.holdCheckTick = now;
            }
            if (now >= p.holdUntilTick)
            {
                SendOnward(p, e, SurvivorAnswer.None);
                return;
            }
            if (now < p.holdCheckTick) return;
            p.holdCheckTick = now + ArrivalHolds.CheckTicks;
            if (e.factionA < 0)
            {
                if (p.contextId < 0)
                {
                    AskAtDoor(p, e);
                    p.contextId = LivingWorldComponent.Instance.NextId();
                }
                return;
            }
            RefreshDoorLetter(p, e, Barrier(p, map));
        }

        private static string Barrier(WorldParty p, Map map)
        {
            Faction blocker = null;
            bool blocked = p.Faction != null && ArrivalHolds.Blocked(map, p.Faction, out blocker);
            p.holdBlockerId = blocker?.loadID ?? -1;
            p.holdBlockerName = blocker?.Name;
            return p.Faction?.HostileTo(Faction.OfPlayer) == true ? "LW_Survivors_DoorHostile".Translate().Resolve()
                : GenHostility.AnyHostileActiveThreatToPlayer(map) ? "LW_Survivors_DoorRaid".Translate().Resolve()
                : blocked ? "LW_Survivors_DoorBlocked".Translate(ArrivalHolds.BlockerText(p).Named("BLOCKER")).Resolve() : null;
        }

        private static ChoiceLetter_ArrivalHold FindLetter(int partyId)
        {
            if (Find.LetterStack == null) return null;
            return Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_ArrivalHold>().FirstOrDefault(l => l.partyId == partyId);
        }

        internal static IEnumerable<DiaOption> DoorChoices(WorldParty p, ChronicleEntry e)
        {
            yield return new DiaOption(TakeChoice(p, e))
            {
                action = () => Choose(p.ID, SurvivorAnswer.Taken), resolveTree = true,
            };
            yield return new DiaOption(FeedChoice(p))
            {
                action = () => Choose(p.ID, SurvivorAnswer.Fed), resolveTree = true,
            };
            yield return new DiaOption("LW_Survivors_Refuse".Translate().Resolve())
            {
                action = () => Choose(p.ID, SurvivorAnswer.Refused), resolveTree = true,
            };
        }

        // A silent town already had its gate and fall notices. Keep the same choice at
        // the door without a third letter. The party command also works after reload.
        internal static void AskAtDoor(WorldParty p, ChronicleEntry e)
        {
            if (!CanChoose(p)) return;
            var node = new DiaNode(DoorText(p, e, Barrier(p, DoorMap(p))));
            node.options.AddRange(DoorChoices(p, e));
            node.options.Add(new DiaOption("LW_Arrival_Wait".Translate()) { resolveTree = true });
            Find.WindowStack.Add(new Dialog_NodeTree(node, title: "LW_Survivors_Label".Translate(e.placeName).Resolve().CapitalizeFirst()));
        }

        private static void RefreshDoorLetter(WorldParty p, ChronicleEntry e, string barrier)
        {
            ChoiceLetter_ArrivalHold letter = FindLetter(p.ID);
            if (letter == null)
            {
                if (p.contextId >= 0) return; // postponed or answered: never make another request
                try { SendDoorLetter(p, e, barrier); }
                catch (Exception ex)
                {
                    p.contextId = -1;
                    LWLog.Warning($"survivor letter: {ex.GetBaseException().Message}");
                }
                return;
            }
            letter.Text = DoorText(p, e, barrier);
        }

        private static void SendDoorLetter(WorldParty p, ChronicleEntry e, string barrier)
        {
            p.contextId = LivingWorldComponent.Instance.NextId();
            var letter = (ChoiceLetter_ArrivalHold)LetterMaker.MakeLetter(LWArrivalDefOf.LW_ArrivalHold);
            letter.partyId = p.ID;
            letter.Label = "LW_Survivors_Label".Translate(e.placeName).Resolve().CapitalizeFirst();
            letter.Text = DoorText(p, e, barrier);
            letter.lookTargets = new LookTargets(p);
            letter.relatedFaction = p.Faction;
            letter.StartTimeout(Math.Max(1, p.holdUntilTick - Find.TickManager.TicksGame));
            Find.LetterStack.ReceiveLetter(letter);
        }

        private static string DoorText(WorldParty p, ChronicleEntry e, string barrier)
        {
            var text = new StringBuilder();
            text.Append("LW_Survivors_Ask".Translate(Math.Max(0, p.holdUntilTick - Find.TickManager.TicksGame)
                .ToStringTicksToPeriod(allowSeconds: false).Named("LEFT")).Resolve());
            if (!string.IsNullOrEmpty(e.text)) text.Append("\n").Append(e.text);
            foreach (Pawn pawn in p.Passengers)
            {
                if (pawn == null) continue;
                Figure f = Figures.Of(pawn);
                if (f != null && e.figures != null && e.figures.Contains(f.id))
                {
                    string name = f.name ?? pawn.LabelShort;
                    text.Append("\n").Append("LW_Survivors_KnownLine".Translate(name.Named("NAME"), f.RoleLabel.Named("ROLE"),
                        KnownReason(f).Named("REASON")).Resolve());
                }
                else
                {
                    string name = pawn.Name?.ToStringFull ?? pawn.LabelShort;
                    text.Append("\n").Append("LW_Survivors_OtherLine".Translate(name.Named("NAME"),
                        (e.placeName ?? "?").Named("TOWN")).Resolve());
                }
            }
            if (barrier != null) text.Append("\n").Append(barrier);
            return text.ToString();
        }

        private static string KnownReason(Figure f)
        {
            if (f.role == FigureRole.Kin)
            {
                Pawn child = Invitations.KnownChild(f.kinOfId);
                string name = child?.Name?.ToStringFull ?? child?.LabelShort ?? "?";
                return "LW_Survivors_KnownKin".Translate(name.Named("CHILD")).Resolve();
            }
            if (f.role == FigureRole.Freed) return "LW_Survivors_KnownFreed".Translate().Resolve();
            if (f.OnceHeld) return ("LW_Survivors_Known" + f.role).Translate().Resolve();
            if (f.Traded > 0) return "LW_Survivors_KnownTrade".Translate().Resolve();
            return "LW_Survivors_KnownVisit".Translate().Resolve();
        }

        internal static void SendOnward(WorldParty p, ChronicleEntry e, SurvivorAnswer answer, bool refugeRetry = false)
        {
            if (p == null || p.Destroyed || e == null) return;
            if (!p.Passengers.Any())
            {
                // The last passenger joined: there is no group left to walk on.
                ArrivalHolds.Release(p);
                p.contextId = -1;
                p.Disband();
                return;
            }
            Settlement origin = LivingWorldComponent.WorldObjectById(e.worldObjectId) as Settlement;
            CompSettlementLife cameFrom = origin?.GetComponent<CompSettlementLife>();
            CompSettlementLife stop = NextStop.Pick(p, cameFrom, requireVisitorsSetting: false, requiredFaction: p.Faction);
            if (stop == null && p.Faction != null) stop = NextStop.Pick(p, cameFrom, requireVisitorsSetting: false);
            if (answer == SurvivorAnswer.Fed && stop != null)
                stop.Settlement.Faction?.TryAffectGoodwillWith(Faction.OfPlayer, 3, canSendMessage: false);
            if (stop == null && refugeRetry)
            {
                Notice(p, e, "LW_Survivors_Lost", null);
                TurnBack(p, e);
                return;
            }
            string key = stop != null ? "LW_Survivors_Onward" : answer switch
            {
                SurvivorAnswer.None => "LW_Survivors_GaveUp",
                SurvivorAnswer.Refused => "LW_Survivors_Refused",
                SurvivorAnswer.Fed => "LW_Survivors_Fed",
                _ => "LW_Survivors_SendOn",
            };
            Notice(p, e, key, stop?.Settlement.Label);
            if (stop == null)
            {
                TurnBack(p, e);
                return;
            }
            ArrivalHolds.Release(p);
            p.contextId = -1;
            p.lw_stopsLeft = refugeRetry && p.lw_stopsLeft == -1 ? -2 : -1; // -2: the second refuge, and the last
            p.Retarget(stop.Settlement);
            p.phase = PartyPhase.Outbound;
        }

        private static void Notice(WorldParty p, ChronicleEntry e, string key, string refuge)
        {
            string town = e.placeName ?? "?";
            string text = key is "LW_Survivors_Onward" or "LW_Survivors_Arrived"
                ? key.Translate(town.Named("TOWN"), (refuge ?? "?").Named("REFUGE")).Resolve()
                : key.Translate(town.Named("TOWN")).Resolve();
            MessageLines.Send(text, new LookTargets(p), MessageTypeDefOf.NeutralEvent);
        }

        private static void TurnBackOff(WorldParty p, ChronicleEntry e)
        {
            if (p != null && e != null && FeatureOff) Notice(p, e, "LW_Survivors_Off", null);
            TurnBack(p, e);
        }

        internal static void TurnBack(WorldParty p, ChronicleEntry e)
        {
            if (p == null || p.Destroyed) return;
            SettleHomes(p, e, null);
            ArrivalHolds.Release(p);
            p.contextId = -1;
            p.phase = PartyPhase.Returning; // they told of an end: nobody walks home, even to a town taken back meanwhile
            p.TurnBack();
        }

        internal static bool AtRefuge(WorldParty p, ChronicleEntry e, Settlement town)
        {
            if (!Enabled)
            {
                TurnBackOff(p, e);
                return false;
            }
            if (p.Faction == null || town.Faction?.IsPlayer == true || Tuning.T == null
                || town.GetComponent<CompSettlementLife>() is not { Active: true } life || Sickness.Shut(life)
                || !NpcVisits.Friendly(LivingWorldComponent.Instance, p.Faction, town.Faction))
            {
                DestinationLost(p);
                return false;
            }
            SettleHomes(p, e, town);
            Notice(p, e, "LW_Survivors_Arrived", town.Label);
            return true; // the arrival worker's normal removal path releases the party after the handoff
        }

        private static void SettleHomes(WorldParty p, ChronicleEntry e, Settlement refuge)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (p == null || e?.figures == null || comp == null || comp.preparedForRemoval || LivingWorldMod.PreparingForRemoval) return;
            p.SnapshotArrival();
            foreach (Pawn pawn in p.Passengers.ToList())
            {
                if (pawn == null || pawn.Dead || pawn.Destroyed || pawn.Discarded || pawn.Faction?.IsPlayer == true) continue;
                Figure f = Figures.Of(pawn);
                bool known = f != null && e.figures != null && e.figures.Contains(f.id)
                    && f.status == FigureStatus.Active && f.pawn == pawn;
                if (refuge != null)
                {
                    if (refuge.Faction == null) continue;
                    if (pawn.Faction != refuge.Faction) pawn.SetFaction(refuge.Faction);
                    if (pawn.Faction != refuge.Faction || !known) continue;
                    if (f.factionId != refuge.Faction.loadID) Commissions.EndGone(f); // the silver set aside goes back to the people who gave it
                    f.factionId = refuge.Faction.loadID;
                    f.homeId = refuge.ID;
                    f.homeName = refuge.Label;
                }
                else
                {
                    if (!known) continue;
                    Faction people = pawn.Faction ?? comp.FactionById(f.factionId);
                    Kin.FindRefuge(f, e.tile, e.worldObjectId, people);
                }
            }
        }

        internal static void DestinationLost(WorldParty p)
        {
            ChronicleEntry e = ForParty(p);
            if (!Enabled && FeatureOff)
            {
                TurnBackOff(p, e);
                return;
            }
            if (p != null && !p.Destroyed && e != null && p.lw_stopsLeft > -2)
            {
                SendOnward(p, e, SurvivorAnswer.None, refugeRetry: true);
                return;
            }
            if (e != null) Notice(p, e, "LW_Survivors_Lost", null);
            TurnBack(p, e);
        }

        internal static void Choose(int partyId, SurvivorAnswer answer)
        {
            WorldParty p = WorldParty.All.FirstOrDefault(x => x.ID == partyId && !x.Destroyed);
            ChronicleEntry e = ForParty(p);
            if (p == null || e == null || !CanChoose(p)) return;
            Map map = DoorMap(p);
            if (Find.TickManager.TicksGame >= p.holdUntilTick)
            {
                SendOnward(p, e, SurvivorAnswer.None);
                return;
            }
            if (answer is SurvivorAnswer.Taken or SurvivorAnswer.Fed)
            {
                if (!Enabled)
                {
                    Notice(p, e, "LW_Survivors_Off", null);
                    TurnBack(p, e);
                    return;
                }
                if (p.Faction == null || p.Faction.HostileTo(Faction.OfPlayer)
                    || ArrivalHolds.Blocked(map, p.Faction, out _) || GenHostility.AnyHostileActiveThreatToPlayer(map))
                {
                    MessageLines.Send("LW_Survivors_BlockedChoice".Translate(), MessageTypeDefOf.RejectInput, historical: false);
                    return;
                }
            }
            switch (answer)
            {
                case SurvivorAnswer.Taken:
                    if (!TakeKnown(p, e, map))
                    {
                        MessageLines.Send("LW_Survivors_TakeFailed".Translate(), MessageTypeDefOf.RejectInput, historical: false);
                        return;
                    }
                    SendOnward(p, e, answer);
                    break;
                case SurvivorAnswer.Fed:
                    if (!Feed(map, p.Passengers.Count()))
                    {
                        MessageLines.Send("LW_Survivors_NoFood".Translate(), MessageTypeDefOf.RejectInput, historical: false);
                        return;
                    }
                    SendOnward(p, e, answer);
                    break;
                case SurvivorAnswer.Refused:
                    SendOnward(p, e, answer);
                    break;
            }
        }

        /// <summary>They step onto the map first and are recruited there: whoever cannot enter stays with the group and has not joined.</summary>
        private static bool TakeKnown(WorldParty p, ChronicleEntry e, Map map)
        {
            var known = new Dictionary<Pawn, Figure>();
            try
            {
                if (!Hostages.EntryAllowed || Faction.OfPlayer == null) return false;
                foreach (Pawn pawn in p.Passengers.ToList())
                {
                    if (pawn == null || pawn.Dead || pawn.Destroyed || pawn.Discarded) continue;
                    Figure f = Figures.Of(pawn);
                    if (f == null || e.figures == null || !e.figures.Contains(f.id) || f.pawn != pawn
                        || pawn.Faction == null || (pawn.Faction.loadID != f.factionId && pawn.Faction != Faction.OfPlayer)) continue;
                    if (f.status != FigureStatus.Active
                        && (f.status != FigureStatus.Joined || pawn.Faction != Faction.OfPlayer)) continue;
                    known.Add(pawn, f);
                }
                if (known.Count == 0) return false;
                p.Disembark(map, known.Keys);
            }
            catch (Exception ex) { LWLog.Warning($"survivor take: {ex.GetBaseException().Message}"); }
            bool all = known.Count > 0;
            foreach ((Pawn pawn, Figure f) in known)
                all &= pawn.Spawned && pawn.Map == map && JoinOnMap(p, e, pawn, f);
            return all;
        }

        private static bool JoinOnMap(WorldParty p, ChronicleEntry e, Pawn pawn, Figure f)
        {
            try
            {
                if (pawn.Faction != Faction.OfPlayer) Roots.RecruitSurvivor(pawn);
            }
            catch (Exception ex) { LWLog.Warning($"survivor recruit {pawn.thingIDNumber}: {ex.GetBaseException().Message}"); }
            if (pawn.Faction != Faction.OfPlayer)
            {
                BoardPassenger(p, pawn);
                return false;
            }
            Roots.RecordSurvivor(pawn, e.worldObjectId, e.placeName, f.factionId);
            f.homeId = e.worldObjectId; // a reload on the road drops the id of a razed town
            return true;
        }

        private static bool Feed(Map map, int count)
        {
            if (count <= 0) return false;
            List<Thing> meals = VisitorPleas.ColonyMeals(map);
            if (meals.Sum(t => t.stackCount) < count) return false;
            int left = count;
            foreach (Thing t in meals)
            {
                int take = Mathf.Min(left, t.stackCount);
                t.SplitOff(take).Destroy();
                left -= take;
                if (left == 0) break;
            }
            return left == 0;
        }

        internal static string TownLine(CompSettlementLife life)
        {
            if (life?.Settlement == null) return null;
            // The entry says who set out for the colony: news of the town only until they walk on from the door.
            WorldParty p = LivingWorldComponent.Instance?.survivorParty;
            return p is { Destroyed: false, lw_stopsLeft: 0 } && ForParty(p) is ChronicleEntry e && e.worldObjectId == life.Settlement.ID ? e.text : null;
        }
    }

    public class PartyWorker_Survivors : PartyWorker
    {
        public override bool ArrivedAtDestination(WorldParty p)
        {
            ChronicleEntry e = Survivors.ForParty(p);
            if (e == null)
            {
                Survivors.TurnBack(p, null);
                return p.Destroyed;
            }
            Map door = Survivors.DoorMap(p);
            if (door != null)
            {
                Survivors.AtDoor(p, e, door);
                return false;
            }
            if (p.Destination is Settlement town && town.Faction?.IsPlayer != true)
                return Survivors.AtRefuge(p, e, town);
            Survivors.DestinationLost(p);
            return false;
        }

        public override void DestinationLost(WorldParty p) => Survivors.DestinationLost(p);

        public override string InspectExtra(WorldParty p)
        {
            ChronicleEntry e = Survivors.ForParty(p);
            if (e == null) return null;
            if (Survivors.DoorLine(p) is string door) return door;
            if (p.Destination is Settlement town && town.Faction?.IsPlayer != true)
                return "LW_Survivors_InspectRoad".Translate(town.Label.Named("REFUGE")).Resolve().CapitalizeFirst();
            return null;
        }
    }
}
