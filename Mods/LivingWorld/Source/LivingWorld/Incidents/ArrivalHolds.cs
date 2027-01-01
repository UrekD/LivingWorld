using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI.Group;

namespace LivingWorld
{
    /// <summary>Where a merchant or visitor party stands at the colony's door. Saved by name on <see cref="WorldParty"/>: never rename or reorder.</summary>
    public enum ArrivalHold : byte { None = 0, Waiting = 1, SendHome = 2, Used = 3, Screening = 4 }

    /// <summary>What the arrival gate tells a worker. Never saved.</summary>
    public enum ArrivalGate : byte { Enter, Wait, GaveUp, SentHome, Lost }

    [DefOf]
    public static class LWArrivalDefOf
    {
        public static LetterDef LW_ArrivalHold;

        static LWArrivalDefOf() => DefOfHelper.EnsureInitializedInCtor(typeof(LWArrivalDefOf));
    }

    /// <summary>
    /// Merchants and visitors that reach the colony while a group of their enemies is on the map (vanilla's own rule for who may arrive) wait outside
    /// for up to a day, and come in when the way is clear or go home. Play only: nothing here runs in the world's history, draws a number or takes an id.
    /// </summary>
    public static class ArrivalHolds
    {
        public const int WaitTicks = GenDate.TicksPerDay, CheckTicks = GenDate.TicksPerHour;
        public static int StatHeld, StatEntered, StatGaveUp, StatSentHome, StatLost;

        /// <summary>Holds may begin and run: a live game, not prepared for removal, not in the world's history, switched on.</summary>
        public static bool Active
        {
            get
            {
                LivingWorldComponent comp = LivingWorldComponent.Instance;
                return comp != null && !comp.preparedForRemoval && !SimClock.InHistory && LivingWorldMod.Settings.arrivalHolds;
            }
        }

        /// <summary>Vanilla's answer decides; <paramref name="blocker"/> is the faction of the first lord that meets every term of it (null: another mod changed vanilla's answer, or none). Pure: no random number.</summary>
        public static bool Blocked(Map map, Faction f, out Faction blocker)
        {
            blocker = null;
            if (!NeutralGroupIncidentUtility.AnyBlockingHostileLord(map, f)) return false;
            Faction mapFaction = map.ParentFaction ?? Faction.OfPlayer;
            List<Lord> lords = map.lordManager.lords;
            for (int i = 0; i < lords.Count; i++)
                if (Blocks(lords[i], f, mapFaction))
                {
                    blocker = lords[i].faction;
                    break;
                }
            return true;
        }

        private static bool Blocks(Lord lord, Faction f, Faction mapFaction)
        {
            Faction lf = lord.faction;
            if (lf == null || lf == f || lf == mapFaction || !HospitalRoster.HasBlocker(lord)) return false;
            LordJob job = lord.LordJob;
            return (job == null || job.CanBlockHostileVisitors) && job is not LordJob_VoluntarilyJoinable && lf.HostileTo(f) && !lf.HostileTo(mapFaction);
        }

        /// <summary>How the player can ask the named blockers to leave; empty when a group of theirs cannot be asked (the game's plain visitors).</summary>
        private static string AskText(WorldParty p, Map map, Faction f)
        {
            string text = "";
            foreach (Lord lord in map.lordManager.lords)
            {
                if (lord.faction?.loadID != p.holdBlockerId || !Blocks(lord, f, map.ParentFaction ?? Faction.OfPlayer)) continue;
                string way = AskText(lord.LordJob, TraderCaravanUtility.FindTrader(lord), BlockerText(p));
                if (way == "") return "";
                if (!text.Contains(way)) text += way;
            }
            return text;
        }

        internal static string AskText(LordJob job, Pawn trader, string blocker)
        {
            if (job is LordJob_TradeWithColony && trader != null && !trader.mindState.traderDismissed)
                return "LW_Arrival_AskTrader".Translate(blocker.Named("BLOCKER"), "DismissTrader".Translate().Named("OPTION")).Resolve();
            if (HospitalityCompat.IsGuestJob(job) && "SendAway".CanTranslate())
                return "LW_Arrival_AskGuests".Translate(blocker.Named("BLOCKER"), "TabGuest".Translate().Named("TAB"), "SendAway".Translate().Named("OPTION")).Resolve();
            return "";
        }

        /// <summary>
        /// The workers' question at arrival: come in, wait (the party stays where it is, its parms kept), or end the visit. The only writer of the hold fields but
        /// <see cref="SendHome"/> and <see cref="Release"/>; every call while waiting is idempotent.
        /// </summary>
        public static ArrivalGate Gate(WorldParty p) => p.deferredParms == null ? ArrivalGate.Enter : Gate(p, IncidentWorkers.ReadDeferred(p.deferredDef));

        internal static ArrivalGate Gate(WorldParty p, IncidentWorker worker)
        {
            if (KeptAway(p, worker))
            {
                if (p.holdState == ArrivalHold.Waiting)
                {
                    StatLost++;
                    Log("lost", p);
                }
                return ArrivalGate.Lost;
            }
            if (p.holdState == ArrivalHold.Screening)
            {
                if (PlagueTravel.Marked(p)) return PlagueTravel.Screen(p, p.deferredParms?.target as Map);
                PlagueTravel.Forget(p);
            }
            ArrivalGate gate = OrdinaryGate(p, worker);
            if (gate != ArrivalGate.Enter || p.holdState == ArrivalHold.Used || !PlagueTravel.Marked(p)) return gate;
            return PlagueTravel.Screen(p, p.deferredParms?.target as Map);
        }

        // The game asks this only before it fires the incident, and the group was on the road since.
        private static bool KeptAway(WorldParty p, IncidentWorker worker) => worker is IncidentWorker_NeutralGroup
            && p.deferredParms?.target is Map map && Find.Maps.Contains(map) && map.IsPlayerHome && map.Tile == p.Tile
            && map.GameConditionManager.ActiveConditions.Any(c => c.def.preventNeutralVisitors);

        private static ArrivalGate OrdinaryGate(WorldParty p, IncidentWorker worker)
        {
            if (worker == null) return ArrivalGate.Lost;
            IncidentParms parms = p.deferredParms;
            if (parms == null) return ArrivalGate.Enter;
            bool canHold = worker.GetType() == typeof(IncidentWorker_TraderCaravanArrival_LW)
                || (p.deferredDef == IncidentDefOf.VisitorGroup && worker.GetType() == typeof(IncidentWorker_VisitorGroup_LW));
            if (p.kind == LWPartyDefOf.LW_Visitors && p.holdState == ArrivalHold.Waiting && !canHold)
            {
                if (!PlagueTravel.Marked(p)) Release(p);
                return ArrivalGate.Enter;
            }
            Map map = parms.target as Map;
            int now = Find.TickManager.TicksGame;
            bool here = map != null && Find.Maps.Contains(map) && map.IsPlayerHome && map.Tile == p.Tile;
            Faction f = parms.faction ?? p.Faction;
            Faction blocker;
            switch (p.holdState)
            {
                case ArrivalHold.None:
                    if (!Active || !canHold || !here || !Blocked(map, f, out blocker)) return ArrivalGate.Enter;
                    p.holdState = ArrivalHold.Waiting;
                    p.holdUntilTick = now + WaitTicks;
                    p.holdCheckTick = now + CheckTicks;
                    Snapshot(p, blocker);
                    StatHeld++;
                    SendLetter(p, map, f);
                    Log("held", p);
                    return ArrivalGate.Wait;
                case ArrivalHold.Waiting:
                    if (!Active || !canHold)
                    {
                        StatEntered++;
                        Log("entered", p);
                        return ArrivalGate.Enter;
                    }
                    if (!here)
                    {
                        StatLost++;
                        Log("lost", p);
                        return ArrivalGate.Lost;
                    }
                    if (now < p.holdCheckTick && now < p.holdUntilTick) return ArrivalGate.Wait;
                    p.holdCheckTick = now + CheckTicks;
                    if (!Blocked(map, f, out blocker))
                    {
                        StatEntered++;
                        Log("entered", p);
                        return ArrivalGate.Enter;
                    }
                    Snapshot(p, blocker);
                    if (now >= p.holdUntilTick)
                    {
                        StatGaveUp++;
                        Log("gaveUp", p);
                        return ArrivalGate.GaveUp;
                    }
                    return ArrivalGate.Wait;
                case ArrivalHold.SendHome:
                    StatSentHome++;
                    Log("sentHome", p);
                    return ArrivalGate.SentHome;
                default:
                    return ArrivalGate.Enter;
            }
        }

        private static void Snapshot(WorldParty p, Faction blocker)
        {
            p.holdBlockerId = blocker?.loadID ?? -1;
            p.holdBlockerName = blocker?.Name;
        }

        private static void Log(string what, WorldParty p)
        {
            if (Testing.AutoTest.Active) LWLog.Message($"[arrivals] {what} {p.Label} by {p.holdBlockerName ?? "?"}");
        }

        private static string ColonyLabel(Map map) => map?.Parent?.Label ?? "?";

        private static void SendLetter(WorldParty p, Map map, Faction f)
        {
            var letter = (ChoiceLetter_ArrivalHold)LetterMaker.MakeLetter(LWArrivalDefOf.LW_ArrivalHold);
            letter.Label = "LW_Arrival_HoldLabel".Translate(p.Label.Named("GROUP")).Resolve().CapitalizeFirst();
            letter.Text = "LW_Arrival_HoldText".Translate(p.Label.Named("GROUP"), f.Name.Named("PEOPLE"), ColonyLabel(map).Named("COLONY"), BlockerText(p).Named("BLOCKER"),
                WaitTicks.ToStringTicksToPeriod(allowSeconds: false).Named("WAIT"), AskText(p, map, f).Named("ASK")).Resolve().CapitalizeFirst()
                + TraderKinds.Paragraph(p);
            letter.lookTargets = new LookTargets(p);
            letter.relatedFaction = p.Faction;
            letter.partyId = p.ID;
            letter.StartTimeout(WaitTicks);
            Find.LetterStack.ReceiveLetter(letter);
        }

        /// <summary>A hold ended (any way): its letters leave the stack and the party is never held again. A no-op unless it was holding.</summary>
        public static void Release(WorldParty p)
        {
            if (!p.Holding) return;
            RemoveLetters(p);
            p.holdState = ArrivalHold.Used;
        }

        /// <summary>The player's choice: a waiting party goes home at its next arrival step. False when holds are off or the party is not waiting.</summary>
        public static bool SendHome(int partyId)
        {
            if (!Active) return false;
            for (int i = 0; i < WorldParty.All.Count; i++)
            {
                WorldParty p = WorldParty.All[i];
                if (p.ID != partyId) continue;
                if (!p.Spawned || p.Destroyed || p.holdState != ArrivalHold.Waiting) return false;
                p.holdState = ArrivalHold.SendHome;
                RemoveLetters(p);
                return true;
            }
            return false;
        }

        /// <summary>A holding party's faction turned hostile to the colony: the worker takes the old, no-visit branch (log line only; the hold's own counters stay as the gate left them).</summary>
        public static void NoteHostile(WorldParty p)
        {
            if (p.Holding) Log("hostile", p);
        }

        public static bool IsWaiting(WorldParty p) => !p.Destroyed && p.holdState == ArrivalHold.Waiting;

        /// <summary>The party is removed (any way): a letter of its hold goes with it. A no-op unless it was holding.</summary>
        public static void Notify_PartyRemoved(WorldParty p)
        {
            if (!p.Holding) return;
            RemoveLetters(p);
        }

        private static void RemoveLetters(WorldParty p)
        {
            LetterStack stack = Find.LetterStack;
            if (stack == null) return;
            foreach (Letter l in stack.LettersListForReading.ToList())
                if (l is ChoiceLetter_ArrivalHold h && h.partyId == p.ID) stack.RemoveLetter(l);
        }

        /// <summary>The message of a visit that ends at the door: who was in the way, or that the player sent them home; any other end keeps the worker's own (null: none).</summary>
        public static void TurnBackMessage(WorldParty p, ArrivalGate g, string fallbackKey) => TurnBackMessage(p, g, fallbackKey, p.deferredParms);

        internal static void TurnBackMessage(WorldParty p, ArrivalGate g, string fallbackKey, IncidentParms parms)
        {
            if (g == ArrivalGate.GaveUp || g == ArrivalGate.SentHome)
            {
                Map map = parms?.target as Map;
                string key = g == ArrivalGate.GaveUp ? "LW_Arrival_GaveUp" : "LW_Arrival_SentHome";
                string text = key.Translate(p.Label.Named("GROUP"), ColonyLabel(map).Named("COLONY"), BlockerText(p).Named("BLOCKER")).Resolve().CapitalizeFirst();
                MessageLines.Send(text, new LookTargets(p), MessageTypeDefOf.NeutralEvent);
                return;
            }
            if (fallbackKey != null) MessageLines.Send(fallbackKey.Translate(p.Label), new LookTargets(p), MessageTypeDefOf.NeutralEvent);
        }

        /// <summary>The ETA line's replacement while the party waits (or turns back from the door); null otherwise. Reads only.</summary>
        public static string InspectLine(WorldParty p)
        {
            if (p.holdState == ArrivalHold.Screening) return PlagueTravel.Door(p);
            Map map = p.deferredParms?.target as Map;
            if (p.holdState == ArrivalHold.Waiting)
                return "LW_Arrival_Inspect".Translate(ColonyLabel(map).Named("COLONY"), BlockerText(p).Named("BLOCKER"),
                    System.Math.Max(0, p.holdUntilTick - Find.TickManager.TicksGame).ToStringTicksToPeriod(allowSeconds: false).Named("LEFT")).Resolve().CapitalizeFirst();
            if (p.holdState == ArrivalHold.SendHome) return "LW_Arrival_InspectSentHome".Translate(ColonyLabel(map).Named("COLONY")).Resolve().CapitalizeFirst();
            return null;
        }

        /// <summary>The BLOCKER phrase of the snapshot: "the people of X", or "others" when no lord could be named.</summary>
        public static string BlockerText(WorldParty p) =>
            p.holdBlockerName != null ? "LW_Arrival_People".Translate(p.holdBlockerName).Resolve() : "LW_Arrival_SomeoneElse".Translate().Resolve();

        public static string Summary() =>
            $"arrivals held={StatHeld} entered={StatEntered} gaveUp={StatGaveUp} sentHome={StatSentHome} lost={StatLost} waiting={WorldParty.All.Count(IsWaiting)}";
    }

    /// <summary>
    /// The prompt of a waiting arrival: Let them wait (closes the window, the letter stays until the hold ends) or Send them home while the party waits; Close only
    /// otherwise (the hold ended, the party is gone, an archived copy). It only records the decision: the party acts on it at its next arrival step.
    /// </summary>
    public class ChoiceLetter_ArrivalHold : ChoiceLetter
    {
        public int partyId = -1;

        public override bool ShouldAutomaticallyOpenLetter => false;

        /// <summary>A right-click would archive the letter, and the archived copy offers Close only: the player's way to send the group home must stay in the stack until the hold ends.</summary>
        public override bool CanDismissWithRightClick => false;

        public override IEnumerable<DiaOption> Choices
        {
            get
            {
                WorldParty p = ArchivedOnly ? null : WorldParty.All.FirstOrDefault(x => x.ID == partyId);
                if (p != null && Survivors.Is(p))
                {
                    if (TimeoutPassed || !Survivors.CanChoose(p))
                    {
                        yield return Option_Close;
                        yield break;
                    }
                    ChronicleEntry e = Survivors.ForParty(p);
                    foreach (DiaOption option in Survivors.DoorChoices(p, e)) yield return option;
                    yield return Option_Postpone;
                    yield break;
                }
                if (p == null || !ArrivalHolds.Active || !ArrivalHolds.IsWaiting(p))
                {
                    yield return Option_Close;
                    yield break;
                }
                yield return new DiaOption("LW_Arrival_Wait".Translate()) { resolveTree = true };
                yield return new DiaOption("LW_Arrival_SendHome".Translate())
                {
                    action = () => ArrivalHolds.SendHome(partyId),
                    resolveTree = true,
                };
            }
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref partyId, "party", -1);
        }
    }
}
