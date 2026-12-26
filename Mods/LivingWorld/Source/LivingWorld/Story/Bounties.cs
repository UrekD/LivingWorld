using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>Where a bounty stands: on offer, the target held in the colony's cells, earned and waiting to be paid;
    /// saved by name, append only.</summary>
    public enum BountyPhase : byte { Open, Held, Due }

    /// <summary>How a bounty ended; never saved.</summary>
    public enum BountyEnd : byte { Paid, HandedOver, Declined, Expired, PosterPeace, PosterHostile, PosterGone, TargetPeace, FellElsewhere, Retired, TargetGone, Off, Removal, LetGo }

    /// <summary>A price on a named warlord: who pays, for whom, how much, until when; the silver is set aside from the
    /// poster's treasury (escrow) at posting and returns on every end that does not pay.</summary>
    public class Bounty : IExposable
    {
        public int id, figureId = -1, factionId = -1, homeId = -1, posterId = -1, reward, postedTick, deadlineTick, heldTick = -1, heldUntil = -1;
        /// <summary>Snapshots for texts after the figure or the faction is gone.</summary>
        public string name, roleLabel, homeName, posterName;
        public BountyPhase phase;

        public void ExposeData()
        {
            Scribe_Values.Look(ref id, "id");
            Scribe_Values.Look(ref figureId, "figure", -1);
            Scribe_Values.Look(ref factionId, "faction", -1);
            Scribe_Values.Look(ref homeId, "home", -1);
            Scribe_Values.Look(ref posterId, "poster", -1);
            Scribe_Values.Look(ref reward, "reward");
            Scribe_Values.Look(ref postedTick, "posted");
            Scribe_Values.Look(ref deadlineTick, "deadline");
            Scribe_Values.Look(ref heldTick, "heldTick", -1);
            Scribe_Values.Look(ref heldUntil, "heldUntil", -1);
            Scribe_Values.Look(ref name, "name");
            Scribe_Values.Look(ref roleLabel, "role");
            Scribe_Values.Look(ref homeName, "homeName");
            Scribe_Values.Look(ref posterName, "posterName");
            Scribe_Values.Look(ref phase, "phase");
        }
    }

    /// <summary>A faction at war with a warlord's faction puts a price on a warlord near the colony: kill them or hand
    /// them over alive and the poster pays by drop pod; play only, every entry returns in history.</summary>
    public static class Bounties
    {
        public static int StatPosted, StatPaid, StatHandedOver, StatEnded;
        /// <summary>Tests: a posting needs no chance roll; payment finds no home map; the silver of the last payment.</summary>
        internal static bool TestPostNow, TestNoHome;
        internal static List<Thing> LastPayment;

        private static LivingWorldTuningDef T => Tuning.T;
        private static int Now => Find.TickManager.TicksGame;
        private static LivingWorldComponent Comp => LivingWorldComponent.Instance;

        public static bool Active => LivingWorldMod.Settings.bounties && Riders.Active;

        private static Map Home => TestNoHome ? null : Neighbourhood.Home;

        public static Bounty For(Figure f)
        {
            LivingWorldComponent comp = Comp;
            if (f == null || comp == null) return null;
            foreach (Bounty b in comp.bounties)
                if (b.figureId == f.id) return b;
            return null;
        }

        private static Bounty ById(LivingWorldComponent comp, int id)
        {
            foreach (Bounty b in comp.bounties)
                if (b.id == id) return b;
            return null;
        }

        // ---- Who, by whom, for how much ----------------------------------------------------------------------------

        /// <summary>The target's home town: spawned and still its faction's; null otherwise.</summary>
        private static Settlement TownOf(Figure f, Faction faction) =>
            LivingWorldComponent.WorldObjectById(f.homeId) is Settlement s && s.Spawned && s.Faction == faction ? s : null;

        private static bool Near(Map home, Settlement town, float radius) =>
            town.Tile.Valid && town.Tile.Layer == home.Tile.Layer && Find.WorldGrid.ApproxDistanceInTiles(home.Tile, town.Tile) <= radius;

        /// <summary>Ranked (target, poster, reward) triples: renowned warlords first, then the more seen and the more killed,
        /// then the lower id; for each, the posters by goodwill, then loadID; pure.</summary>
        public static List<(Figure target, Faction poster, int reward)> Candidates(LivingWorldComponent comp, Map home)
        {
            var result = new List<(Figure, Faction, int)>();
            if (comp == null || home == null || !home.Tile.Valid) return result;
            float radius = Neighbourhood.Radius(home.Tile, T.bountyRange);
            var targets = new List<Figure>();
            foreach (Figure f in comp.figures)
            {
                if (f.role != FigureRole.Warlord || !f.Available || For(f) != null) continue;
                Faction faction = comp.FactionById(f.factionId);
                if (faction == null || faction.defeated || !FactionState.IsSimulated(faction) || !Diplomacy.Diplomatic(faction)
                    || !faction.HostileTo(Faction.OfPlayer) || faction.leader == f.pawn) continue;
                Settlement town = TownOf(f, faction);
                if (town == null || !Near(home, town, radius)) continue;
                targets.Add(f);
            }
            targets.Sort((a, b) =>
            {
                if (a.Renowned != b.Renowned) return a.Renowned ? -1 : 1;
                int sa = a.visits + a.kills, sb = b.visits + b.kills;
                return sa != sb ? sb.CompareTo(sa) : a.id.CompareTo(b.id);
            });
            var posters = new List<Faction>();
            foreach (Figure f in targets)
            {
                Faction faction = comp.FactionById(f.factionId);
                posters.Clear();
                foreach (FactionState fs in comp.factionStates)
                {
                    Faction p = fs.faction;
                    if (p == null || p == faction || !FactionState.IsSimulated(p) || !Diplomacy.Diplomatic(p) || p.HostileTo(Faction.OfPlayer) || p.PlayerGoodwill < T.bountyMinGoodwill) continue;
                    if (!Diplomacy.AtOdds(comp, p, faction) || Tributaries.IsClient(p) || HasBountyOf(comp, p) || !HasTownNear(fs, home, radius)) continue;
                    posters.Add(p);
                }
                posters.Sort((a, b) => a.PlayerGoodwill != b.PlayerGoodwill ? b.PlayerGoodwill.CompareTo(a.PlayerGoodwill) : a.loadID.CompareTo(b.loadID));
                foreach (Faction p in posters)
                {
                    int reward = Reward(f, p, home);
                    if (reward > 0) result.Add((f, p, reward));
                }
            }
            return result;
        }

        private static bool HasBountyOf(LivingWorldComponent comp, Faction poster)
        {
            foreach (Bounty b in comp.bounties)
                if (b.posterId == poster.loadID) return true;
            return false;
        }

        private static bool HasTownNear(FactionState fs, Map home, float radius)
        {
            foreach (CompSettlementLife s in fs.settlements)
                if (s.Active && s.Settlement.Faction == fs.faction && Near(home, s.Settlement, radius)) return true;
            return false;
        }

        /// <summary>The silver: the colony's threat points scaled (more for a dread warlord), between the floor and the
        /// ceiling, at most a share of the poster's treasury, in fifties; 0 below the floor.</summary>
        public static int Reward(Figure f, Faction poster, Map home)
        {
            float points = StorytellerUtility.DefaultThreatPointsNow(home) * T.bountyThreatFactor * (f.Renowned ? Careers.DreadWarlordPoints : 1f);
            float treasury = Comp?.ExistingStateFor(poster)?.treasury ?? 0f;
            float silver = Mathf.Min(Mathf.Clamp(points, T.bountyMin, T.bountyMax), T.bountyTreasuryShare * treasury);
            int reward = Mathf.FloorToInt(silver / 50f) * 50;
            return reward < T.bountyMin ? 0 : reward;
        }

        // ---- Validity ----------------------------------------------------------------------------------------------

        /// <summary>Why the bounty does not hold (the first reason), or null; pure, and an earned bounty
        /// (<see cref="BountyPhase.Due"/>) is never in question.</summary>
        public static BountyEnd? Validate(Bounty b) => Check(b, dying: false);

        /// <summary>As <see cref="Validate"/>; <paramref name="dying"/>: the death is the event being judged, so their
        /// status says nothing.</summary>
        private static BountyEnd? Check(Bounty b, bool dying)
        {
            if (b.phase == BountyPhase.Due) return null;
            LivingWorldComponent comp = Comp;
            Faction poster = comp.FactionById(b.posterId), faction = comp.FactionById(b.factionId);
            if (poster == null || poster.defeated) return BountyEnd.PosterGone;
            if (poster.HostileTo(Faction.OfPlayer)) return BountyEnd.PosterHostile;
            if (faction != null && !faction.defeated && !Diplomacy.AtOdds(comp, poster, faction)) return BountyEnd.PosterPeace;
            Figure f = Figures.ById(b.figureId);
            if (faction == null || faction.defeated || f == null || f.status == FigureStatus.Gone || f.status == FigureStatus.Joined || (f.pawn != null && faction.leader == f.pawn)
                || (b.phase == BountyPhase.Open && f.status == FigureStatus.Captured && (f.pawn == null || Prisoners.RecordOf(f.pawn) == null))) return BountyEnd.TargetGone;
            if (f.status == FigureStatus.Retired) return BountyEnd.Retired;
            if (!dying && b.phase == BountyPhase.Open && f.status == FigureStatus.Dead) return BountyEnd.FellElsewhere;
            if (!faction.HostileTo(Faction.OfPlayer)) return BountyEnd.TargetPeace;
            if (b.phase == BountyPhase.Open && Now > b.deadlineTick) return BountyEnd.Expired;
            return null;
        }

        // ---- Posting -----------------------------------------------------------------------------------------------

        /// <summary>The riding clause for a carried figure: the marching kind's line, neutral when the kind is unresolved.</summary>
        internal static string RideKey(PartyKindDef kind) =>
            kind != null && kind == LWPartyDefOf.LW_RaidingParty ? "LW_Audit_RidingRaidingParty"
            : kind != null && kind == LWPartyDefOf.LW_WarBand ? "LW_Audit_Riding"
            : "LW_Audit_RidingUnknown";

        /// <summary>The open-matters riding clause, by the same rule.</summary>
        internal static string BountyRidesKey(PartyKindDef kind) =>
            kind != null && kind == LWPartyDefOf.LW_RaidingParty ? "LW_Audit_BountyRidesRaidingParty"
            : kind != null && kind == LWPartyDefOf.LW_WarBand ? "LW_Audit_BountyRides"
            : "LW_Audit_BountyRidesUnknown";

        /// <summary>Sets the poster's silver aside, records the bounty and tells the colony.</summary>
        public static Bounty Post(Figure f, Faction poster, int reward)
        {
            LivingWorldComponent comp = Comp;
            int now = Now;
            FactionState fs = comp.StateFor(poster);
            if (fs != null) fs.treasury -= reward;
            var b = new Bounty
            {
                id = comp.NextId(), figureId = f.id, factionId = f.factionId, homeId = f.homeId, posterId = poster.loadID, reward = reward, postedTick = now,
                deadlineTick = now + T.bountyDays * GenDate.TicksPerDay, name = f.name, roleLabel = f.RoleLabel, homeName = f.homeName, posterName = poster.Name, phase = BountyPhase.Open,
            };
            comp.bounties.Add(b);
            comp.lastBountyTick = now;
            StatPosted++;
            WorldParty band = Riders.PartyOf(f);
            Settlement town = LivingWorldComponent.WorldObjectById(f.homeId) as Settlement;
            NamedArgument pawn = f.pawn.Named("PAWN");
            TaggedString text = "LW_BountyText".Translate(poster.NameColored.Named("POSTER"), reward.Named("SILVER"), f.name.Named("NAME"), (band == null ? b.roleLabel : "LW_Audit_Warlord".Translate().Resolve()).Named("ROLE"));
            text += band != null
                ? RideKey(band.kind).Translate(pawn)
                : f.Available
                    ? "LW_BountyAtHome".Translate(pawn, (f.homeName ?? "?").Named("HOME"))
                    : "LW_BountyNoBand".Translate(pawn);
            text += "LW_BountyHow".Translate(pawn, T.bountyDays.Named("DAYS"));
            LookTargets look = band != null ? WorldParty.VisibleOnLayer(band) ? new LookTargets(band) : LookTargets.Invalid
                : town != null ? new LookTargets(town) : LookTargets.Invalid;
            Find.LetterStack.ReceiveLetter("LW_BountyLabel".Translate(f.name), text, LetterDefOf.NeutralEvent, look, poster);
            return b;
        }

        // ---- Daily -------------------------------------------------------------------------------------------------

        internal static void DailyCheck(LivingWorldComponent comp)
        {
            if (!Riders.EntryAllowed) return;
            if (!Active)
            {
                for (int i = comp.bounties.Count - 1; i >= 0; i--) End(comp.bounties[i], BountyEnd.Off);
                Riders.Reconcile(comp);
                TestPostNow = false;
                return;
            }
            Riders.Reconcile(comp);
            int now = Now;
            for (int i = comp.bounties.Count - 1; i >= 0; i--)
            {
                if (i >= comp.bounties.Count) continue;
                Bounty b = comp.bounties[i];
                try
                {
                    switch (b.phase)
                    {
                        case BountyPhase.Due:
                            TryPay(b);
                            break;
                        case BountyPhase.Held:
                            DailyHeld(comp, b, now);
                            break;
                        default:
                            DailyOpen(comp, b);
                            break;
                    }
                }
                catch (System.Exception e)
                {
                    LWLog.ErrorOnce("bounty daily: " + e, 0x4c570b21);
                }
            }
            try
            {
                TryPostNew(comp, now);
            }
            catch (System.Exception e)
            {
                LWLog.ErrorOnce("bounty posting: " + e, 0x4c570b28);
            }
            TestPostNow = false;
        }

        private static void TryPostNew(LivingWorldComponent comp, int now)
        {
            if (!TestPostNow && Neighbourhood.InFirstDays(now)) return;
            if (comp.bounties.Count >= T.bountyMaxOpen || now - comp.lastBountyTick < T.bountyGapDays * GenDate.TicksPerDay) return;
            Map home = Home;
            if (home == null) return;
            List<(Figure target, Faction poster, int reward)> candidates = Candidates(comp, home);
            if (candidates.Count == 0 || !(TestPostNow || Rand.Chance(T.bountyChancePerDay))) return;
            (Figure target, Faction poster, int reward) = candidates[0];
            Post(target, poster, reward);
        }

        private static void DailyOpen(LivingWorldComponent comp, Bounty b)
        {
            Figure f = Figures.ById(b.figureId);
            if (f != null && f.status == FigureStatus.Captured && f.pawn != null && Prisoners.RecordOf(f.pawn) is PrisonerRecord r)
            {
                Notify_Captured(r); // a missed hook
                return;
            }
            if (Validate(b) is BountyEnd why) End(b, why);
        }

        private static void DailyHeld(LivingWorldComponent comp, Bounty b, int now)
        {
            Figure f = Figures.ById(b.figureId);
            PrisonerRecord r = f?.pawn == null ? null : Prisoners.RecordOf(f.pawn);
            if (r == null || r.capturedTick != b.heldTick)
            {
                // The captivity this was held for is over without a word (a throw).
                RemoveLetters(b);
                if (f != null && f.status == FigureStatus.Dead) Earned(b);
                else if (r != null && f?.pawn != null && f.status == FigureStatus.Captured) Hold(b, r);
                else End(b, f?.pawn == null ? BountyEnd.TargetGone : BountyEnd.LetGo);
                return;
            }
            if (now > b.heldUntil) End(b, BountyEnd.Declined);
            else if (Validate(b) is BountyEnd why) End(b, why);
        }

        /// <summary>The target died (in custody or by the colony's hand) and the bounty still holds: it is earned.</summary>
        private static void Earned(Bounty b)
        {
            if (Validate(b) is BountyEnd why)
            {
                End(b, why);
                return;
            }
            TryPay(b);
        }

        // ---- The target dies, is taken, is let go ------------------------------------------------------------------

        /// <summary>A figure died: a bounty on them is earned when the colony did it and it still holds.</summary>
        internal static void Notify_TargetDied(Figure f, bool byPlayer)
        {
            try
            {
                Riders.Release(f);
                if (!Active) return;
                Bounty b = For(f);
                if (b == null || b.phase != BountyPhase.Open) return;
                if (Check(b, dying: true) is BountyEnd why)
                {
                    End(b, why);
                    return;
                }
                if (!byPlayer)
                {
                    End(b, BountyEnd.FellElsewhere);
                    return;
                }
                TryPay(b);
            }
            catch (System.Exception e)
            {
                LWLog.ErrorOnce("bounty kill: " + e, 0x4c570b22);
            }
        }

        /// <summary>A pawn became the colony's prisoner: if they are a bounty's target, the colony may hand them over.</summary>
        internal static void Notify_Captured(PrisonerRecord r)
        {
            try
            {
                Figure f = Figures.Of(r.pawn);
                if (f == null) return;
                Riders.Release(f);
                if (!Active) return;
                Bounty b = For(f);
                if (b == null || b.phase == BountyPhase.Due || (b.phase == BountyPhase.Held && b.heldTick == r.capturedTick)) return;
                Hold(b, r);
            }
            catch (System.Exception e)
            {
                LWLog.ErrorOnce("bounty capture: " + e, 0x4c570b23);
            }
        }

        /// <summary>The bounty is held for this captivity (a new letter; an older captivity's is removed) while it still
        /// holds; a bounty already held keeps its phase and never expires.</summary>
        private static void Hold(Bounty b, PrisonerRecord r)
        {
            RemoveLetters(b);
            if (Validate(b) is BountyEnd why)
            {
                End(b, why);
                return;
            }
            int now = Now;
            b.phase = BountyPhase.Held;
            b.heldTick = r.capturedTick;
            b.heldUntil = now + T.bountyHandOverDays * GenDate.TicksPerDay;
            Pawn p = r.pawn;
            Faction poster = Comp.FactionById(b.posterId), faction = Comp.FactionById(b.factionId);
            var letter = (ChoiceLetter_BountyHandOver)LetterMaker.MakeLetter(LWLetterDefOf.LW_BountyHandOver);
            letter.Label = "LW_BountyHandOverLabel".Translate(b.name.Named("NAME"), b.posterName.Named("POSTER"));
            letter.Text = "LW_BountyHandOverText".Translate(b.posterName.Named("POSTER"), b.reward.Named("SILVER"), p.Named("PAWN"), (faction?.Name ?? "?").Named("FACTION"),
                T.bountyHandOverDays.Named("DAYS"));
            letter.lookTargets = p;
            letter.relatedFaction = poster;
            letter.bountyId = b.id;
            letter.heldTick = b.heldTick;
            letter.prisoner = p;
            letter.StartTimeout(b.heldUntil - now);
            Find.LetterStack.ReceiveLetter(letter);
        }

        /// <summary>A captivity of the colony ended (before its record is removed): what became of a bounty held for it.</summary>
        internal static void Notify_CaptivityEnded(PrisonerRecord r, HostageEnd end)
        {
            try
            {
                Figure f = r.pawn == null ? null : Figures.Of(r.pawn);
                Bounty b = f == null ? null : For(f);
                if (b == null && r.pawn == null) b = HeldAt(r); // the pawn is gone from the record (a destroyed pawn through a save)
                if (b == null || b.phase != BountyPhase.Held || b.heldTick != r.capturedTick || end == HostageEnd.HandedOver) return;
                RemoveLetters(b);
                switch (end)
                {
                    case HostageEnd.Died:
                        Earned(b);
                        break;
                    case HostageEnd.Escaped:
                        b.phase = BountyPhase.Open;
                        b.heldTick = b.heldUntil = -1;
                        if (Validate(b) is BountyEnd why) End(b, why);
                        else MessageLines.Send("LW_BountyStands".Translate(b.name.Named("NAME"), b.posterName.Named("POSTER")), MessageTypeDefOf.NeutralEvent);
                        break;
                    case HostageEnd.Ransomed:
                    case HostageEnd.Released:
                        End(b, BountyEnd.LetGo);
                        break;
                    case HostageEnd.Peace:
                        End(b, BountyEnd.TargetPeace);
                        break;
                    default:
                        End(b, BountyEnd.TargetGone);
                        break;
                }
            }
            catch (System.Exception e)
            {
                LWLog.ErrorOnce("bounty captivity end: " + e, 0x4c570b24);
            }
        }

        /// <summary>The bounty held for this captivity, found without its pawn.</summary>
        private static Bounty HeldAt(PrisonerRecord r)
        {
            foreach (Bounty b in Comp.bounties)
                if (b.phase == BountyPhase.Held && b.heldTick == r.capturedTick && b.factionId == r.factionId) return b;
            return null;
        }

        /// <summary>The target of a bounty stands on a map in a group: say so. True when the colony was told.</summary>
        internal static bool Notify_TargetOnMap(Figure f, Map map)
        {
            try
            {
                if (!Active || f?.pawn == null || For(f) is not Bounty b || b.phase != BountyPhase.Open) return false;
                MessageLines.Send("LW_BountyTargetHere".Translate(f.pawn.Named("PAWN"), b.posterName.Named("POSTER"), b.reward.Named("SILVER")), f.pawn, MessageTypeDefOf.NeutralEvent);
                return true;
            }
            catch (System.Exception e)
            {
                LWLog.ErrorOnce("bounty target here: " + e, 0x4c570b25);
                return false;
            }
        }

        // ---- The hand-over letter ----------------------------------------------------------------------------------

        private static Bounty HeldFor(ChoiceLetter_BountyHandOver l)
        {
            LivingWorldComponent comp = Comp;
            Bounty b = comp == null ? null : ById(comp, l.bountyId);
            return b != null && b.phase == BountyPhase.Held && b.heldTick == l.heldTick ? b : null;
        }

        /// <summary>Why the captive cannot be handed over now (a keyed reason), or null.</summary>
        public static string HandOverBlocked(ChoiceLetter_BountyHandOver l)
        {
            Bounty b = HeldFor(l);
            if (b == null || !Active || Validate(b) != null) return "LW_BountyOff";
            return Hostages.ReturnBlocked(l.prisoner, l.heldTick);
        }

        /// <summary>The colony hands the captive over: their people take them away and the poster pays.</summary>
        public static void HandOver(ChoiceLetter_BountyHandOver l)
        {
            if (HandOverBlocked(l) != null) return;
            Bounty b = HeldFor(l);
            LivingWorldComponent comp = Comp;
            try
            {
                Pawn p = l.prisoner;
                PrisonerRecord r = Prisoners.RecordOf(p);
                Faction faction = comp.FactionById(b.factionId);
                b.phase = BountyPhase.Due;
                RemoveLetters(b);
                Diplomacy.AddGrudge(comp.StateFor(faction), Faction.OfPlayer, 25f, "LW_Grudge_HandedOver".Translate(b.name).Resolve());
                Prisoners.Drop(comp, r, faction, HostageEnd.HandedOver);
                p.guest.SetGuestStatus(null);
                if (p.Spawned) p.DeSpawn();
                Find.WorldPawns.PassToWorld(p, PawnDiscardDecideMode.Discard);
                ChronicleEventDef def = LWChronicleDefOf.LW_BountyHandedOver;
                comp.chronicle.RecordIfAvailable(def, Text(def, b), Faction.OfPlayer, comp.FactionById(b.posterId), LivingWorldComponent.WorldObjectById(b.homeId), silent: true);
                MessageLines.Send("LW_BountyHandedOverMsg".Translate(b.posterName.Named("POSTER"), p.Named("PAWN")), MessageTypeDefOf.PositiveEvent);
                TryPay(b, handedOver: true);
            }
            catch (System.Exception e)
            {
                LWLog.ErrorOnce("bounty hand-over: " + e, 0x4c570b26);
                // Due is set before the captive goes; a throw that left them in the cells must not pay.
                if (b.phase == BountyPhase.Due && comp.bounties.Contains(b) && l.prisoner != null && Prisoners.RecordOf(l.prisoner) != null) b.phase = BountyPhase.Held;
            }
        }

        /// <summary>The colony keeps the captive: the offer lapses.</summary>
        public static void Keep(ChoiceLetter_BountyHandOver l)
        {
            Bounty b = HeldFor(l);
            if (b != null) End(b, BountyEnd.Declined);
        }

        // ---- Payment and ends --------------------------------------------------------------------------------------

        private static string Text(ChronicleEventDef def, Bounty b) =>
            def.text.Formatted(b.name.Named("NAME"), b.roleLabel.Named("ROLE"), b.posterName.Named("POSTER"), Faction.OfPlayer.Name.Named("COLONY"), b.reward.Named("SILVER")).Resolve();

        /// <summary>Pays an earned bounty: the record is removed first (one payment), the silver drops at the colony by
        /// pod; with no home map it stays due and is tried daily.</summary>
        internal static bool TryPay(Bounty b, bool handedOver = false)
        {
            LivingWorldComponent comp = Comp;
            try
            {
                if (comp == null || !comp.bounties.Contains(b)) return false;
                bool first = b.phase != BountyPhase.Due;
                b.phase = BountyPhase.Due;
                Map home = Home;
                if (home == null)
                {
                    if (first) MessageLines.Send("LW_BountyOwed".Translate(b.posterName.Named("POSTER"), b.reward.Named("SILVER"), b.name.Named("NAME")), MessageTypeDefOf.NeutralEvent);
                    return false;
                }
                comp.bounties.Remove(b);
                RemoveLetters(b);
                Faction poster = comp.FactionById(b.posterId);
                Thing silver = ThingMaker.MakeThing(ThingDefOf.Silver);
                silver.stackCount = b.reward;
                LastPayment = new List<Thing> { silver };
                Commissions.DropPay(LastPayment, DropCellFinder.TradeDropSpot(home), home, poster);
                if (poster != null && !poster.defeated) poster.TryAffectGoodwillWith(Faction.OfPlayer, T.bountyGoodwill, canSendMessage: false, reason: LWHistoryDefOf.LW_FoughtOurEnemies);
                if (handedOver)
                {
                    StatHandedOver++;
                    return true;
                }
                ChronicleEventDef def = LWChronicleDefOf.LW_BountyPaid;
                comp.chronicle.RecordIfAvailable(def, Text(def, b), Faction.OfPlayer, poster, LivingWorldComponent.WorldObjectById(b.homeId));
                StatPaid++;
                return true;
            }
            catch (System.Exception e)
            {
                LWLog.ErrorOnce("bounty payment: " + e, 0x4c570b27);
                return false;
            }
        }

        /// <summary>The bounty ends without a payment: the poster's silver comes back (if it still has a state), our letter
        /// goes, and a message says why (not for Off and Removal).</summary>
        internal static void End(Bounty b, BountyEnd why)
        {
            LivingWorldComponent comp = Comp;
            if (comp == null || !comp.bounties.Remove(b)) return;
            RemoveLetters(b);
            if (why == BountyEnd.Paid || why == BountyEnd.HandedOver) return;
            Faction poster = comp.FactionById(b.posterId);
            FactionState fs = poster == null ? null : comp.ExistingStateFor(poster);
            if (fs != null) fs.treasury += b.reward;
            StatEnded++;
            if (why == BountyEnd.Off || why == BountyEnd.Removal) return;
            Settlement town = LivingWorldComponent.WorldObjectById(b.homeId) as Settlement;
            string text = ("LW_BountyEnd_" + why).Translate(b.name.Named("NAME"), b.posterName.Named("POSTER"), (comp.FactionById(b.factionId)?.Name ?? "?").Named("FACTION")).Resolve();
            if (town != null) MessageLines.Send(text, new LookTargets(town), MessageTypeDefOf.NeutralEvent);
            else MessageLines.Send(text, MessageTypeDefOf.NeutralEvent);
        }

        /// <summary>Takes our hand-over letter for this bounty off the stack.</summary>
        private static void RemoveLetters(Bounty b)
        {
            foreach (Letter l in Find.LetterStack.LettersListForReading.ToArray())
                if (l is ChoiceLetter_BountyHandOver h && h.bountyId == b.id) Find.LetterStack.RemoveLetter(l);
        }

        internal static void Notify_PreparedForRemoval(LivingWorldComponent comp)
        {
            if (comp == null) return;
            for (int i = comp.bounties.Count - 1; i >= 0; i--) End(comp.bounties[i], BountyEnd.Removal);
        }

        // ---- The Region page ---------------------------------------------------------------------------------------

        private static string Left(int ticks) => Mathf.Max(0, ticks).ToStringTicksToPeriod(allowSeconds: false);

        /// <summary>The open matters of the bounties (reads only: nothing ends or pays here).</summary>
        internal static IEnumerable<Matter> Matters(int now)
        {
            LivingWorldComponent comp = Comp;
            if (comp == null || !Active) yield break;
            foreach (Bounty b in comp.bounties)
            {
                Figure f = Figures.ById(b.figureId);
                Settlement town = LivingWorldComponent.WorldObjectById(b.homeId) as Settlement;
                GlobalTargetInfo home = town != null ? new GlobalTargetInfo(town) : GlobalTargetInfo.Invalid;
                NamedArgument poster = b.posterName.Named("POSTER"), silver = b.reward.Named("SILVER"), name = b.name.Named("NAME");
                var m = new Matter { kind = MatterKind.Bounty, sortId = b.id, target = home };
                switch (b.phase)
                {
                    case BountyPhase.Open:
                        WorldParty band = f == null ? null : Riders.PartyOf(f);
                        m.what = "LW_Matter_Bounty".Translate(poster, silver, name, (band == null ? b.roleLabel : "LW_Audit_Warlord".Translate().Resolve()).Named("ROLE")).Resolve();
                        if (band != null) m.what += BountyRidesKey(band.kind).Translate().Resolve();
                        m.dueTick = b.deadlineTick;
                        m.due = "LW_Matter_Left".Translate(Left(b.deadlineTick - now)).Resolve();
                        m.target = band != null ? WorldParty.VisibleOnLayer(band) ? new GlobalTargetInfo(band) : GlobalTargetInfo.Invalid : f?.pawn != null && f.pawn.Spawned ? new GlobalTargetInfo(f.pawn) : home;
                        break;
                    case BountyPhase.Held:
                        m.what = "LW_Matter_BountyHeld".Translate(name, poster, silver).Resolve();
                        m.dueTick = b.heldUntil;
                        m.due = "LW_Matter_Left".Translate(Left(b.heldUntil - now)).Resolve();
                        if (f?.pawn != null && f.pawn.Spawned) m.target = new GlobalTargetInfo(f.pawn);
                        break;
                    default:
                        m.what = "LW_Matter_BountyDue".Translate(poster, silver, name).Resolve();
                        break;
                }
                m.urgent = m.dueTick >= 0 && m.dueTick - now < GenDate.TicksPerDay;
                yield return m;
            }
        }

        internal static void ResetStatics()
        {
            StatPosted = StatPaid = StatHandedOver = StatEnded = 0;
            Riders.StatAssigned = Riders.StatSwapped = 0;
            TestPostNow = TestNoHome = false;
            LastPayment = null;
            Interception.LastContext = null;
        }
    }

    /// <summary>Hand the captive over to the poster for the silver, or keep them; silence is no answer, the offer
    /// lapses with its time.</summary>
    public class ChoiceLetter_BountyHandOver : ChoiceLetter
    {
        public int bountyId = -1, heldTick = -1;
        public Pawn prisoner;

        public override bool CanDismissWithRightClick => false;

        public override IEnumerable<DiaOption> Choices
        {
            get
            {
                if (ArchivedOnly)
                {
                    yield return Option_Close;
                    yield break;
                }
                string name = prisoner?.LabelShort ?? "?";
                LivingWorldComponent comp = LivingWorldComponent.Instance;
                int reward = 0;
                foreach (Bounty b in comp?.bounties ?? new List<Bounty>())
                    if (b.id == bountyId) reward = b.reward;
                string blocked = Bounties.HandOverBlocked(this);
                var hand = new DiaOption("LW_BountyHandOver".Translate(name, reward))
                {
                    action = () =>
                    {
                        Bounties.HandOver(this);
                        Find.LetterStack.RemoveLetter(this);
                    },
                    resolveTree = true,
                };
                if (blocked != null) hand.Disable(blocked.Translate());
                yield return hand;
                yield return new DiaOption("LW_BountyKeep".Translate(name))
                {
                    action = () =>
                    {
                        Bounties.Keep(this);
                        Find.LetterStack.RemoveLetter(this);
                    },
                    resolveTree = true,
                };
                yield return Option_Postpone;
            }
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref bountyId, "lw_bounty", -1);
            Scribe_Values.Look(ref heldTick, "lw_held", -1);
            Scribe_References.Look(ref prisoner, "lw_prisoner");
        }
    }
}
