using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI.Group;

namespace LivingWorld
{
    /// <summary>How a request for a fallen figure's body ended; never saved.</summary>
    public enum WarDeadEnd : byte { Returned, Lost, Revived, TownGone, Lapsed, Off, Removal }

    /// <summary>A request: the people of a fallen figure ask for the body; the dead pawn is the identity, held by reference
    /// (never a copy), and everything else is a snapshot for texts after the figure or the town is gone.</summary>
    public class WarDeadRecord : IExposable
    {
        public int id = -1, figureId = -1, factionId = -1, homeId = -1, diedTick, deadlineTick, vendettaCause = -1;
        /// <summary>The corpse from this death, even if the same pawn is resurrected and killed again.</summary>
        public int corpseId = -1;
        /// <summary>The figure's dead pawn, by reference (null if it was discarded at a save).</summary>
        public Pawn pawn;
        public string name, roleLabel, homeName, factionName;
        /// <summary>Asked: the letter was sent; Captive: died in the colony's cells; ByColony: the colony's doing (its blow, its
        /// home, its keeping); Eases: returning the body eases the grudge the death gave.</summary>
        public bool asked, captive, byColony, eases;
        internal bool captiveCauseVerified;

        public void ExposeData()
        {
            // A pawn gone from the game entirely: the request is lost with it (it ends after the load).
            if (Scribe.mode == LoadSaveMode.Saving && pawn?.Discarded == true)
            {
                Pawn discarded = null;
                Scribe_References.Look(ref discarded, "pawn", saveDestroyedThings: true);
            }
            else Scribe_References.Look(ref pawn, "pawn", saveDestroyedThings: true);
            Scribe_Values.Look(ref id, "id", -1);
            Scribe_Values.Look(ref figureId, "figure", -1);
            Scribe_Values.Look(ref factionId, "faction", -1);
            Scribe_Values.Look(ref homeId, "home", -1);
            Scribe_Values.Look(ref diedTick, "died");
            Scribe_Values.Look(ref deadlineTick, "deadline");
            Scribe_Values.Look(ref vendettaCause, "vendetta", -1);
            Scribe_Values.Look(ref corpseId, "corpseId", -1);
            Scribe_Values.Look(ref name, "name");
            Scribe_Values.Look(ref roleLabel, "role");
            Scribe_Values.Look(ref homeName, "homeName");
            Scribe_Values.Look(ref factionName, "factionName");
            Scribe_Values.Look(ref asked, "asked");
            Scribe_Values.Look(ref captive, "captive");
            Scribe_Values.Look(ref byColony, "byColony");
            Scribe_Values.Look(ref eases, "eases");
            Scribe_Values.Look(ref captiveCauseVerified, "lw_captiveCauseVerified", false);
            // Early saves have only the pawn reference. Its corpse's holder may still be in PostLoadInit.
            if (Scribe.mode == LoadSaveMode.PostLoadInit && corpseId < 0 && pawn != null)
                LongEventHandler.ExecuteWhenFinished(MatchLegacyCorpse);
        }

        private void MatchLegacyCorpse()
        {
            if (pawn is { Dead: true, Discarded: false } && pawn.Corpse is { Destroyed: false } corpse && corpse.timeOfDeath == diedTick)
                corpseId = corpse.thingIDNumber;
        }
    }

    /// <summary>When a figure of another faction dies and leaves a body, their people ask for it: a caravan carrying it home is
    /// thanked in memory, an unridden vendetta called off and a feud laid down; nothing here draws a random number.</summary>
    public static class WarDead
    {
        internal static int StatRecorded, StatAsked, StatReturned, StatEnded;
        /// <summary>Tests: what the last return did to a feud.</summary>
        internal static FeudRest LastFeudRest;
        /// <summary>Tests: the checks (and the UI tour) arm the part; other plans' figure kills make no requests, so plan life
        /// can measure the natural ones.</summary>
        internal static bool Armed;

        private static readonly HashSet<Corpse> returningCorpses = new HashSet<Corpse>();

        private static LivingWorldTuningDef T => Tuning.T;
        private static int Now => Find.TickManager.TicksGame;
        private static LivingWorldComponent Comp => LivingWorldComponent.Instance;

        public static bool Active => LivingWorldMod.Settings.figures && LivingWorldMod.Settings.warDead && Riders.EntryAllowed;

        public static WarDeadRecord For(Pawn p)
        {
            LivingWorldComponent comp = Comp;
            if (p == null || comp == null) return null;
            foreach (WarDeadRecord r in comp.warDead)
                if (r.pawn == p) return r;
            return null;
        }

        private static WarDeadRecord ById(LivingWorldComponent comp, int id)
        {
            foreach (WarDeadRecord r in comp.warDead)
                if (r.id == id) return r;
            return null;
        }

        /// <summary>The one body: the corpse of the record's pawn while the pawn is dead and the corpse stands, in any rot
        /// stage and wherever held; never another corpse.</summary>
        public static Corpse BodyOf(WarDeadRecord r)
        {
            Pawn p = r?.pawn;
            if (p == null || p.Discarded || !p.Dead) return null;
            Corpse c = p.Corpse;
            return c != null && !c.Destroyed && c.thingIDNumber == r.corpseId ? c : null;
        }

        /// <summary>The caravan of the colony whose pawn's inventory holds the body.</summary>
        public static Caravan CarriedBy(WarDeadRecord r)
        {
            Corpse c = BodyOf(r);
            if (c == null || c.Spawned || c.ParentHolder is not Pawn_InventoryTracker tracker) return null;
            Caravan caravan = tracker.pawn?.GetCaravan();
            return caravan != null && caravan.IsPlayerControlled ? caravan : null;
        }

        private static Settlement HomeOf(WarDeadRecord r) => LivingWorldComponent.WorldObjectById(r.homeId) as Settlement;

        private static bool TownOf(WarDeadRecord r, Settlement town) => town is { Spawned: true } && town.Faction?.loadID == r.factionId;

        private static Settlement StandingHome(WarDeadRecord r, Settlement knownTown = null)
        {
            Settlement home = knownTown?.ID == r.homeId ? knownTown : HomeOf(r);
            return TownOf(r, home) ? home : null;
        }

        private static Settlement Destination(WarDeadRecord r) => StandingHome(r) ?? FindTown(r.factionId);

        private static string HomeLabel(WarDeadRecord r) => Destination(r)?.Label ?? r.homeName ?? "?";

        /// <summary>The town takes this body: a spawned town of the faction that asks, the home town or, when the home is gone
        /// or held by another, any town of theirs.</summary>
        public static bool AcceptsAt(WarDeadRecord r, Settlement town)
        {
            return r != null && TownOf(r, town) && !Sickness.Shut(town.GetComponent<CompSettlementLife>())
                && (town.ID == r.homeId || StandingHome(r) == null);
        }

        /// <summary>Why the caravan cannot hand the body over at this town now (resolved text), or null.</summary>
        public static string WhyNot(WarDeadRecord r, Settlement town, Caravan caravan)
        {
            if (!Active) return "LW_WarDead_Unavailable".Translate().Resolve();
            if (r == null || Validate(r) != null) return "LW_WarDead_Gone".Translate().Resolve();
            Corpse body = BodyOf(r);
            return HandoverRefusal(r, town, caravan, caravan == null || body == null ? null : CaravanInventoryUtility.GetOwnerOf(caravan, body));
        }

        private static string HandoverRefusal(WarDeadRecord r, Settlement town, Caravan caravan, Pawn owner)
        {
            if (owner == null) return "LW_WarDead_NotCarried".Translate().Resolve();
            if (Sickness.Shut(town?.GetComponent<CompSettlementLife>())) return "LW_Sick_Inspect".Translate().Resolve();
            if (!AcceptsAt(r, town) || !caravan.Spawned || caravan.Tile != town.Tile || !caravan.IsPlayerControlled)
                return NotHere(r, HomeLabel(r));
            return StopReason(r, town, caravan);
        }

        private static string NotHere(WarDeadRecord r, string home) =>
            "LW_WarDead_NotHere".Translate(r.name.Named("NAME"), home.Named("HOME")).Resolve();

        private static string StopReason(WarDeadRecord r, Settlement town, Caravan caravan)
        {
            if (caravan.pather.Moving) return "LW_WarDead_Moving".Translate(town.Label.Named("HOME")).Resolve();
            if (r.captive && !r.asked) return "LW_WarDead_CaptivePending".Translate().Resolve();
            return null;
        }

        /// <summary>Why the request ends now (the first reason), or null; pure.</summary>
        public static WarDeadEnd? Validate(WarDeadRecord r)
        {
            if (r.pawn is { Discarded: false } pawn && (!pawn.Dead || r.corpseId >= 0 && pawn.Corpse is Corpse c && c.thingIDNumber != r.corpseId))
                return WarDeadEnd.Revived;
            if (BodyOf(r) == null) return WarDeadEnd.Lost;
            LivingWorldComponent comp = Comp;
            Faction f = comp?.FactionById(r.factionId);
            if (f == null || f.defeated || FindTown(r.factionId) == null) return WarDeadEnd.TownGone;
            if (Now > r.deadlineTick) return WarDeadEnd.Lapsed;
            return null;
        }

        private static Settlement FindTown(int factionId)
        {
            foreach (Settlement s in Find.WorldObjects.Settlements)
                if (s.Spawned && s.Faction?.loadID == factionId) return s;
            return null;
        }

        /// <summary>The map is a settlement of that faction: the body is on its own ground already; pure.</summary>
        public static bool OnOwnGround(MapParent parent, int factionId) =>
            parent is Settlement s && s.Faction != null && s.Faction.loadID == factionId;

        /// <summary>Whether to withhold goodwill for a death attributable to the colony or ambiguous in its fight.</summary>
        internal static bool ByColony(Figure f, Pawn p, DamageInfo? dinfo)
        {
            Faction player = Faction.OfPlayer;
            Faction attacker = dinfo?.Instigator?.Faction;
            Map map = p.MapHeld;
            if ((attacker != null && attacker == player) || map?.IsPlayerHome == true || Feuds.SlayerOf(f, dinfo) != null || f.status == FigureStatus.Captured)
                return true;
            if (dinfo?.Instigator is Pawn ally && ally.GetLord()?.LordJob is LordJob_AssistColony) return true;
            if (dinfo?.Instigator is Pawn { MentalState.sourceFaction: Faction source } && source == player) return true;
            if (attacker?.HostileTo(p.Faction) == true || attacker?.HostileTo(player) == true) return false;
            if (map == null || p.Faction?.HostileTo(player) != true) return false;
            // Bleeding can kill without an instigator, so away from home the colony is credited with an enemy's ambiguous
            // death while its people, mechs, or an allied force helping it are still in the encounter.
            foreach (Pawn pawn in map.mapPawns.SpawnedPawnsInFaction(player))
                if (!pawn.IsPrisoner) return true;
            foreach (Lord lord in map.lordManager.lords)
                if (lord.LordJob is LordJob_AssistColony) return true;
            return false;
        }

        // ---- A figure dies ------------------------------------------------------------------------------------------

        /// <summary>After <see cref="Figures.Notify_Died"/>: a figure who dies with a body outside their own ground is asked for.</summary>
        internal static void Notify_Died(Pawn p, Corpse corpse, DamageInfo? dinfo, Figure f, bool deathGrudge, int vendettaCause)
        {
            if (!Active || (Testing.AutoTest.Active && Testing.AutoTest.Plan != "life" && !Armed)) return;
            LivingWorldComponent comp = Comp;
            if (comp == null || p == null || p.Discarded || !p.Dead || p.RaceProps?.Humanlike != true) return;
            if (f == null || (f.status != FigureStatus.Dead && f.status != FigureStatus.Captured)) return;
            if (corpse == null || corpse != p.Corpse || corpse.Destroyed || returningCorpses.Contains(corpse)) return;
            if (For(p) is WarDeadRecord previous)
            {
                if (previous.corpseId == corpse.thingIDNumber || corpse != p.Corpse || corpse.Destroyed) return;
                End(previous, WarDeadEnd.Revived);
            }
            Faction faction = comp.FactionById(f.factionId);
            if (faction == null || faction.IsPlayer || faction.defeated || !FactionState.IsSimulated(faction) || FindTown(f.factionId) == null) return;
            if (OnOwnGround(corpse.MapHeld?.Parent, faction.loadID) || comp.warDead.Count >= T.warDeadMaxOpen) return;
            int now = Now;
            bool captive = f.status == FigureStatus.Captured, byColony = ByColony(f, p, dinfo);
            var r = new WarDeadRecord
            {
                id = comp.NextId(), pawn = p, corpseId = corpse.thingIDNumber, figureId = f.id, factionId = faction.loadID, homeId = f.homeId, name = f.name, roleLabel = f.RoleLabel, factionName = faction.Name,
                diedTick = now, deadlineTick = now + T.warDeadDays * GenDate.TicksPerDay, captive = captive, byColony = byColony,
                eases = !byColony || deathGrudge || (captive && Prisoners.RecordOf(p)?.diedCaptive == true), vendettaCause = vendettaCause,
            };
            r.homeName = Commissions.IssuerTown(f.homeId, faction)?.Label ?? f.homeName;
            // Attribution and home labels can call other mods. A re-kill there may already have
            // published the replacement body. Revalidate after those callbacks, just before insertion.
            int limit = T.warDeadMaxOpen;
            if (Comp != comp || For(p) != null || corpse != p.Corpse || corpse.Destroyed
                || returningCorpses.Contains(corpse) || comp.warDead.Count >= limit) return;
            comp.warDead.Add(r);
            StatRecorded++;
        }

        // ---- Daily: end, or ask ----------------------------------------------------------------------------------------

        internal static void DailyCheck(LivingWorldComponent comp)
        {
            if (!Active)
            {
                for (int i = comp.warDead.Count - 1; i >= 0; i--) End(comp.warDead[i], WarDeadEnd.Off);
                return;
            }
            for (int i = comp.warDead.Count - 1; i >= 0; i--)
            {
                if (i >= comp.warDead.Count) continue;
                WarDeadRecord r = comp.warDead[i];
                try
                {
                    if (Validate(r) is WarDeadEnd why) End(r, why);
                    else if (!r.asked) Ask(comp, r);
                }
                catch (System.Exception e)
                {
                    LWLog.ErrorOnce("war dead daily: " + e, 0x4c570c02);
                }
            }
        }

        private static string Left(int ticks) => Mathf.Max(0, ticks).ToStringTicksToPeriod(allowSeconds: false, allowYears: false);

        private static void Ask(LivingWorldComponent comp, WarDeadRecord r)
        {
            if (r.captive)
            {
                // The prisoner sweep may still owe this death its grievance and vendetta.
                if (Prisoners.RecordOf(r.pawn) != null) return;
            }
            r.asked = true;
            StatAsked++;
            Faction f = comp.FactionById(r.factionId);
            Settlement town = Destination(r);
            string home = town?.Label ?? r.homeName ?? "?";
            TaggedString text = "LW_WarDeadAskText".Translate((f?.Name ?? r.factionName ?? "?").Named("FACTION"), home.Named("HOME"), r.name.Named("NAME"), r.roleLabel.Named("ROLE"),
                Left(r.deadlineTick - Now).Named("DAYS"));
            if (f != null && f.HostileTo(Faction.OfPlayer)) text += "LW_WarDeadAskTruce".Translate(home.Named("HOME"));
            if (SwornFor(comp, r) is Figure avenger) text += "LW_WarDeadAskFeud".Translate(avenger.name.Named("AVENGER"), r.name.Named("NAME"));
            Corpse body = BodyOf(r);
            Caravan carrier = CarriedBy(r);
            LookTargets look = body != null && body.SpawnedParentOrMe is Thing held ? new LookTargets(held) : carrier != null ? new LookTargets(carrier) : town != null ? new LookTargets(town) : LookTargets.Invalid;
            if (LivingWorldMod.Settings.worldParties) text += "LW_Courier_Ask".Translate();
            Find.LetterStack.ReceiveLetter("LW_WarDeadAskLabel".Translate(r.name.Named("NAME")), text, LetterDefOf.NeutralEvent, look, f);
        }

        /// <summary>The open feud of the faction sworn for this name (an avenger), or null.</summary>
        private static Figure SwornFor(LivingWorldComponent comp, WarDeadRecord r)
        {
            foreach (Figure a in comp.figures)
                if (a.FeudOpen && a.Alive && a.factionId == r.factionId && a.avenges == r.name) return a;
            return null;
        }

        // ---- At the town: command and way ----------------------------------------------------------------------------

        /// <summary>A command for every request whose body this caravan carries and whose people own the town it stands at.</summary>
        public static IEnumerable<Gizmo> CaravanGizmos(CompSettlementLife life, Caravan caravan)
        {
            if (!Active || caravan == null || !caravan.IsPlayerControlled || !caravan.Spawned ||
                life?.parent is not Settlement { Spawned: true } town || town.Tile != caravan.Tile || town.Faction == null) yield break;
            Faction faction = town.Faction;
            foreach (WarDeadRecord r in Comp.warDead)
            {
                if (r.factionId != faction.loadID) continue;
                Corpse body = BodyOf(r);
                if (body == null || CaravanInventoryUtility.GetOwnerOf(caravan, body) == null) continue;
                // The callback holds ids and the caravan, never the figure: it runs later, when the request may be gone.
                int recordId = r.id;
                Settlement destination = StandingHome(r, town) ?? town;
                string home = destination.Label;
                NamedArgument name = r.name.Named("NAME");
                string reason = faction.defeated || Now > r.deadlineTick ? "LW_WarDead_Gone".Translate().Resolve() :
                    destination != town ? NotHere(r, home) : StopReason(r, town, caravan);
                string desc = "LW_WarDead_Desc".Translate(name, r.roleLabel.Named("ROLE"), home.Named("HOME"), faction.Name.Named("FACTION")).Resolve();
                string confirm = "LW_WarDead_Confirm".Translate(name, home.Named("HOME")).Resolve();
                yield return Handover.Command("LW_WarDead_Label".Translate(name).Resolve(), desc, confirm, () => Return(recordId, caravan, town), reason, LWIcons.ReturnBody);
            }
        }

        /// <summary>For a hostile people's town: "bring them home under a flag of truce" sends the caravan there; the command
        /// is on the tile.</summary>
        public static IEnumerable<FloatMenuOption> FloatMenuOptions(CompSettlementLife life, Caravan caravan)
        {
            if (!Active || life?.parent is not Settlement town || !CanRouteTo(town, caravan)) yield break;
            foreach (WarDeadRecord r in Comp.warDead)
            {
                if (!HasTruceCargo(r, town, caravan)) continue;
                int recordId = r.id;
                yield return new FloatMenuOption("LW_WarDead_Truce".Translate(r.name.Named("NAME"), town.Label.Named("HOME")).Resolve(), () => RouteUnderTruce(recordId, town, caravan));
            }
        }

        private static bool CanRouteTo(Settlement town, Caravan caravan) =>
            caravan is { Spawned: true, IsPlayerControlled: true } && town is { Spawned: true } && caravan.Tile != town.Tile &&
            town.Faction is { defeated: false } f && f.HostileTo(Faction.OfPlayer);

        private static bool HasTruceCargo(WarDeadRecord r, Settlement town, Caravan caravan) =>
            r != null && Now <= r.deadlineTick && BodyOf(r) is Corpse body && CaravanInventoryUtility.GetOwnerOf(caravan, body) != null && AcceptsAt(r, town);

        private static void RouteUnderTruce(int recordId, Settlement town, Caravan caravan)
        {
            if (!Active || !CanRouteTo(town, caravan)) return;
            WarDeadRecord r = ById(Comp, recordId);
            if (!HasTruceCargo(r, town, caravan) || !caravan.pather.StartPath(town.Tile, null, repathImmediately: true)) return;
            MessageLines.Send("LW_WarDead_TruceMsg".Translate(r.name.Named("NAME"), town.Label.Named("HOME")), new LookTargets(caravan), MessageTypeDefOf.NeutralEvent);
        }

        // ---- The return -------------------------------------------------------------------------------------------------

        private static bool Refused(string reason)
        {
            MessageLines.Send(reason, MessageTypeDefOf.RejectInput, historical: false);
            return false;
        }

        /// <summary>Revalidate the handover, reserve it by removing the record, and commit when the corpse is consumed.</summary>
        public static bool Return(int recordId, Caravan caravan, Settlement town)
        {
            if (!Active) return Refused("LW_WarDead_Unavailable".Translate().Resolve());
            LivingWorldComponent comp = Comp;
            WarDeadRecord r = ById(comp, recordId);
            if (r == null) return Refused("LW_WarDead_Gone".Translate().Resolve());
            if (Validate(r) is WarDeadEnd why)
            {
                End(r, why);
                return Refused("LW_WarDead_Gone".Translate().Resolve());
            }
            Corpse corpse = BodyOf(r);
            Pawn owner = caravan == null || corpse == null ? null : CaravanInventoryUtility.GetOwnerOf(caravan, corpse);
            string reason = HandoverRefusal(r, town, caravan, owner);
            if (reason != null) return Refused(reason);
            return CommitReturn(comp, r, corpse, town, ReturnMode.Personal, owner, caravan);
        }

        internal static bool Deliver(WorldParty p)
        {
            if (!Couriers.Eligible(p, out WarDeadRecord r, out Corpse corpse, out Settlement town)) return false;
            return CommitReturn(Comp, r, corpse, town, p.courier.mode, null, null);
        }

        // Destruction can throw either side of the actual commit, even after clearing the inner pawn.
        internal static bool Consume(Corpse corpse, Pawn pawn)
        {
            if (corpse == null || pawn == null || corpse.InnerPawn != pawn || !returningCorpses.Add(corpse)) return false;
            ThingOwner inventory = corpse.holdingOwner;
            try
            {
                ReturnEffect("consumption", 0x4c570c03, () => corpse.Destroy());
                if (corpse.Destroyed)
                {
                    if (corpse.holdingOwner != null) ReturnEffect("cargo cleanup", 0x4c570c08, () => corpse.holdingOwner?.Remove(corpse));
                    return true;
                }
                if (corpse.InnerPawn == null && pawn is { Dead: true, Discarded: false, holdingOwner: null })
                    ReturnEffect("pawn recovery", 0x4c570c07, () => corpse.InnerPawn = pawn);
                if (pawn.Corpse == corpse && !corpse.Spawned && corpse.holdingOwner == null)
                    ReturnEffect("cargo recovery", 0x4c570c11, () => inventory?.TryAdd(corpse, canMergeWithExistingStacks: false));
                return false;
            }
            finally { returningCorpses.Remove(corpse); }
        }

        private static bool CommitReturn(LivingWorldComponent comp, WarDeadRecord r, Corpse corpse, Settlement town,
            ReturnMode mode, Pawn owner, Caravan caravan)
        {
            bool personal = mode == ReturnMode.Personal;
            WorldParty p = Couriers.For(r.id);
            CourierLoad load = personal ? null : p?.courier;
            int percent = personal ? 100 : mode == ReturnMode.Kin ? 70 : 40;
            Faction f = town.Faction;
            string where = town.Label;
            int index = comp.warDead.IndexOf(r);
            if (index < 0 || returningCorpses.Contains(corpse) || !personal && load == null)
                return personal && Refused("LW_WarDead_Gone".Translate().Resolve());
            comp.warDead.RemoveAt(index);
            if (!Consume(corpse, r.pawn))
            {
                if (BodyOf(r) == corpse && corpse.InnerPawn == r.pawn && (corpse.Spawned ||
                    corpse.holdingOwner is ThingOwner holder && holder.IndexOf(corpse) >= 0))
                    comp.warDead.Insert(Mathf.Min(index, comp.warDead.Count), r);
                return personal && Refused("LW_WarDead_HandoverFailed".Translate().Resolve());
            }

            if (load != null) load.creditClosed = true;
            if (personal && p?.courier.Local == true) ReturnEffect("call off", 0x4c570c12, () => Couriers.Cancel(p));
            StatReturned++;
            if (!r.byColony) ReturnEffect("goodwill", 0x4c570c09, () =>
            {
                if (f.HasGoodwill) f.TryAffectGoodwillWith(Faction.OfPlayer, (int)((long)T.warDeadGoodwill * percent / 100), canSendMessage: false);
            });
            if (r.eases) ReturnEffect("grudge", 0x4c570c0a, () => EaseGrudge(comp, f));
            ReturnEffect("fame", 0x4c570c0b, () =>
            {
                if (StandingHome(r, town)?.GetComponent<CompSettlementLife>() is CompSettlementLife home)
                    home.fame = Mathf.Clamp(home.fame + T.warDeadFame * (percent / 100f), -1f, 1f);
            });
            bool vendetta = false;
            if (!r.captive || r.captiveCauseVerified)
                ReturnEffect("vendetta", 0x4c570c0c, () => vendetta = Revenge.CancelCause(comp, r.factionId, r.vendettaCause));
            // Told before the oath it lays to rest.
            ReturnEffect("chronicle", 0x4c570c0e, () =>
            {
                ChronicleEventDef def = LWChronicleDefOf.LW_WarDeadReturned;
                string entry = personal ? def.text.Formatted(r.name.Named("NAME"), r.roleLabel.Named("ROLE"), where.Named("HOME"), Faction.OfPlayer.Name.Named("COLONY")).Resolve()
                    : Couriers.Receipt(load, where, true);
                ChronicleEntry e = comp.chronicle.RecordIfAvailable(def, entry,
                    Faction.OfPlayer, f, town, silent: true);
                Figures.AddDeed(Figures.ById(r.figureId), e);
            });
            Figure avenger = null;
            FeudRest rest = FeudRest.None;
            ReturnEffect("feud", 0x4c570c0d, () => rest = Feuds.Notify_BodyReturned(comp, r.factionId, r.name, out avenger));
            LastFeudRest = rest;
            if (personal) ReturnEffect("carrier deed", 0x4c570c0f, () =>
            {
                Pawn carrier = owner.IsFreeColonist ? owner : BestCaravanPawnUtility.FindBestNegotiator(caravan);
                if (carrier != null) Legends.Add(carrier, "LW_Deed_BroughtHome".Translate(r.name, r.roleLabel, where).Resolve());
            });
            ReturnEffect("letter", 0x4c570c10, () =>
            {
                TaggedString text = !personal ? Couriers.Receipt(load, where, false) : "LW_WarDeadReturnedText".Translate(where.Named("HOME"), r.name.Named("NAME"), r.roleLabel.Named("ROLE"), (f?.Name ?? r.factionName ?? "?").Named("FACTION"),
                    Faction.OfPlayer.Name.Named("COLONY"));
                if (vendetta) text += "LW_WarDeadReturned_Vendetta".Translate(r.name.Named("NAME"));
                if (rest == FeudRest.Ended) text += "LW_WarDeadReturned_FeudEnded".Translate(avenger.name.Named("AVENGER"), r.name.Named("NAME"));
                else if (rest == FeudRest.Softened) text += "LW_WarDeadReturned_FeudSoftened".Translate(avenger.name.Named("AVENGER"), (avenger.nemesisName ?? "?").Named("SLAYER"), r.name.Named("NAME"));
                if (load != null) load.resultSent = true;
                Find.LetterStack.ReceiveLetter("LW_WarDeadReturnedLabel".Translate(r.name.Named("NAME")), text, LetterDefOf.PositiveEvent, town, f);
            });
            return true;
        }

        private static void ReturnEffect(string desc, int key, System.Action apply)
        {
            try
            {
                apply();
            }
            catch (System.Exception e)
            {
                LWLog.ErrorOnce("war dead return " + desc + ": " + e, key);
            }
        }

        /// <summary>Takes up to the tuned relief off the faction's grievances against the colony, in list order, keeping each
        /// reason; one left below 1 goes, as decay would take it, and never below zero.</summary>
        private static void EaseGrudge(LivingWorldComponent comp, Faction f)
        {
            FactionState fs = comp.ExistingStateFor(f);
            if (fs == null) return;
            float relief = Mathf.Min(T.warDeadGrudgeRelief, Diplomacy.GrudgeAgainst(fs, Faction.OfPlayer));
            for (int i = 0; i < fs.grievances.Count && relief > 0f; i++)
            {
                Grievance g = fs.grievances[i];
                if (g.otherFactionId != Faction.OfPlayer.loadID) continue;
                float take = Mathf.Min(relief, g.amount);
                g.amount -= take;
                relief -= take;
                if (g.amount < 1f) fs.grievances.RemoveAt(i--);
            }
        }

        // ---- Ends ----------------------------------------------------------------------------------------------------------

        /// <summary>The request ends without a return: it goes, and a message says why when it was asked (not for Off, Removal
        /// and Revived); no end costs anything.</summary>
        internal static void End(WarDeadRecord r, WarDeadEnd why)
        {
            LivingWorldComponent comp = Comp;
            if (comp == null || !comp.warDead.Remove(r)) return;
            StatEnded++;
            if (Couriers.Ended(r, why)) return;
            if (!r.asked || (why != WarDeadEnd.Lost && why != WarDeadEnd.TownGone && why != WarDeadEnd.Lapsed)) return;
            Faction f = comp.FactionById(r.factionId);
            Settlement town = Destination(r);
            string text = ("LW_WarDeadEnd_" + why).Translate(r.name.Named("NAME"), (town?.Label ?? r.homeName ?? "?").Named("HOME"), (f?.Name ?? r.factionName ?? "?").Named("FACTION")).Resolve();
            if (town != null) MessageLines.Send(text, new LookTargets(town), MessageTypeDefOf.NeutralEvent);
            else MessageLines.Send(text, MessageTypeDefOf.NeutralEvent);
        }

        internal static void Notify_PreparedForRemoval(LivingWorldComponent comp)
        {
            if (comp == null) return;
            for (int i = comp.warDead.Count - 1; i >= 0; i--) End(comp.warDead[i], WarDeadEnd.Removal);
        }

        // ---- Legibility ------------------------------------------------------------------------------------------------

        /// <summary>The town's inspect line for the dead its people ask for, or null.</summary>
        public static string TownLine(CompSettlementLife life)
        {
            LivingWorldComponent comp = Comp;
            if (comp == null || life == null || !Active) return null;
            string line = null;
            foreach (WarDeadRecord r in comp.warDead)
            {
                if (r.homeId != life.parent.ID || !TownOf(r, life.Settlement)) continue;
                string one = "LW_WarDead_TownLine".Translate(Left(r.deadlineTick - Now), r.name.Named("NAME")).Resolve();
                line = line == null ? one : line + "\n" + one;
            }
            return line;
        }

        /// <summary>The corpse's inspect line when it is a request's body, or null.</summary>
        public static string CorpseLine(Corpse c)
        {
            LivingWorldComponent comp = Comp;
            if (c != null && Couriers.ForBody(c) is WorldParty p) return Couriers.Status(p);
            if (comp == null || c == null || comp.warDead.Count == 0 || !Active) return null;
            foreach (WarDeadRecord r in comp.warDead)
                if (r.pawn != null && r.pawn == c.InnerPawn && BodyOf(r) == c)
                    return "LW_WarDead_CorpseLine".Translate(Left(r.deadlineTick - Now), (comp.FactionById(r.factionId)?.Name ?? r.factionName ?? "?").Named("FACTION"), HomeLabel(r).Named("HOME")).Resolve();
            return null;
        }

        /// <summary>The open matters of the requests (reads only: nothing ends or returns here).</summary>
        internal static IEnumerable<Matter> Matters(int now)
        {
            LivingWorldComponent comp = Comp;
            if (comp == null || comp.preparedForRemoval || LivingWorldMod.PreparingForRemoval) yield break;
            foreach (WorldParty p in Couriers.Trips)
                if (p.courier.stage != TripStage.Homeward) yield return Couriers.MatterFor(p, now);
            if (!Active) yield break;
            foreach (WarDeadRecord r in comp.warDead)
            {
                if (Couriers.For(r.id) != null) continue;
                Settlement town = Destination(r);
                Corpse body = BodyOf(r);
                Caravan carrier = CarriedBy(r);
                var m = new Matter { kind = MatterKind.WarDead, sortId = r.id, dueTick = r.deadlineTick };
                m.what = "LW_Matter_WarDead".Translate(r.name.Named("NAME"), (town?.Label ?? r.homeName ?? "?").Named("HOME")).Resolve();
                if (carrier != null) m.what += "LW_Matter_WarDeadCarried".Translate(carrier.LabelCap.Named("CARAVAN")).Resolve();
                m.due = "LW_Matter_Left".Translate(Left(r.deadlineTick - now)).Resolve();
                m.target = carrier != null ? new GlobalTargetInfo(carrier) : body != null && body.SpawnedParentOrMe is Thing held ? new GlobalTargetInfo(held) : town != null ? new GlobalTargetInfo(town) : GlobalTargetInfo.Invalid;
                m.urgent = r.deadlineTick - now < GenDate.TicksPerDay;
                yield return m;
            }
        }

        internal static void ResetStatics()
        {
            StatRecorded = StatAsked = StatReturned = StatEnded = 0;
            LastFeudRest = FeudRest.None;
            Armed = false;
            returningCorpses.Clear();
        }
    }

    /// <summary>A body someone asks for says so on its inspect pane.</summary>
    [HarmonyPatch(typeof(Corpse), nameof(Corpse.GetInspectString))]
    public static class Patch_Corpse_GetInspectString_WarDead
    {
        static void Postfix(Corpse __instance, ref string __result)
        {
            try
            {
                if (WarDead.CorpseLine(__instance) is string line) __result = __result.NullOrEmpty() ? line : __result + "\n" + line;
            }
            catch (System.Exception e)
            {
                LWLog.ErrorOnce("war dead corpse line: " + e, 0x4c570c01);
            }
        }
    }
}
