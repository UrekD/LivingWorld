using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI.Group;

namespace LivingWorld
{
    /// <summary>A prisoner of the colony with a return address: where they came from and what became of them.</summary>
    public class PrisonerRecord : IExposable
    {
        public Pawn pawn;
        // SetGuestStatus changes faction before the game sets IsSlave.
        [Unsaved] internal bool enslaving;
        public int factionId = -1;
        public int homeId = -1;
        public string homeName;
        public string name;
        public int capturedTick;
        /// <summary>The faith they had at capture (<see cref="Faiths.KeyOf"/>); null in an older save.</summary>
        internal string lw_faith;
        public bool offered;
        public bool diedCaptive;
        /// <summary>Hostages (Story/Hostages.cs): the prisoner's standing with their people (snapshotted at capture), the next
        /// renewed offer due, offers made, rescue bands sent, the hostage-since tick and the queued rescue (-1: none).</summary>
        public HostageKind lw_kind;
        public int lw_nextOffer = -1, lw_offers, lw_rescues, lw_since = -1, lw_rescueDue = -1;
        /// <summary>The town the last ransom letter named (-1: none, or an older save).</summary>
        internal int lw_ransomTown = -1;
        /// <summary>How they were let go, when They Remember told it (Compat/TheyRememberCompat.cs); else null.</summary>
        internal string lw_farewell;
        /// <summary>The Chronicle's line of the day they left, for the known person they become (<see cref="Figures.RegisterOnceHeld"/>).</summary>
        [Unsaved] internal ChronicleEntry leftEntry;

        public void ExposeData()
        {
            Scribe_References.Look(ref pawn, "pawn", saveDestroyedThings: true);
            Scribe_Values.Look(ref factionId, "faction", -1);
            Scribe_Values.Look(ref homeId, "home", -1);
            Scribe_Values.Look(ref homeName, "homeName");
            Scribe_Values.Look(ref name, "name");
            Scribe_Values.Look(ref capturedTick, "captured");
            Scribe_Values.Look(ref lw_faith, "lw_faith");
            Scribe_Values.Look(ref offered, "offered");
            Scribe_Values.Look(ref diedCaptive, "diedCaptive");
            Scribe_Values.Look(ref lw_kind, "lw_kind");
            Scribe_Values.Look(ref lw_nextOffer, "lw_nextOffer", -1);
            Scribe_Values.Look(ref lw_offers, "lw_offers");
            Scribe_Values.Look(ref lw_rescues, "lw_rescues");
            Scribe_Values.Look(ref lw_since, "lw_since", -1);
            Scribe_Values.Look(ref lw_rescueDue, "lw_rescueDue", -1);
            Scribe_Values.Look(ref lw_ransomTown, "lw_ransomTown", -1);
            Scribe_Values.Look(ref lw_farewell, "lw_farewell");
        }
    }

    /// <summary>Someone who went down on the colony's map and the town their group came from: the game takes them off the group at that moment.</summary>
    public class DownedRecord : IExposable
    {
        public int pawnId = -1, factionId = -1, townId = -1;
        public string townName;

        public void ExposeData()
        {
            Scribe_Values.Look(ref pawnId, "pawn", -1);
            Scribe_Values.Look(ref factionId, "faction", -1);
            Scribe_Values.Look(ref townId, "town", -1);
            Scribe_Values.Look(ref townName, "townName");
        }
    }

    /// <summary>What a town last heard about its people held by the colony, or sent away by it (visitors bring it up). Saved by name.</summary>
    public enum CaptiveNews : byte { None, Released, Ransomed, Executed, CastOut }

    /// <summary>Prisoners and the reckoning: a captured raider or visitor belongs to a real town whose faction offers a
    /// ransom after a few days; release is remembered kindly, a death in colony hands brings a grudge.</summary>
    public static class Prisoners
    {
        public const int OfferAfterDays = 3;
        /// <summary>How long a ransom letter waits for its answer.</summary>
        public const int OfferDays = 3;
        public static int StatOffers;
        /// <summary>Tests: offer at once instead of after a few days.</summary>
        public static bool TestOfferNow;

        public static PrisonerRecord RecordOf(Pawn p)
        {
            foreach (PrisonerRecord r in LivingWorldComponent.Instance.prisoners)
                if (r.pawn == p) return r;
            return null;
        }

        /// <summary>A pawn of a simulated faction became the colony's prisoner.</summary>
        public static void Notify_Captured(Pawn p) => Notify_Captured(p, CaptureOrigin(p));

        // Vanilla detaches the lord during SetGuestStatus; keep the recorded provenance even when no live settlement
        // remains from which to derive effects.
        internal static (Faction faction, int id, string label) CaptureOrigin(Pawn p)
        {
            Faction faction = p?.Faction;
            if (!Hostages.EntryAllowed || faction?.def == null || faction.defeated ||
                !FactionState.IsSimulated(faction) || !p.RaceProps.Humanlike) return default;
            if (Figures.Of(p) is Figure f && f.homeId >= 0)
                return f.factionId == faction.loadID ? (faction, f.homeId, f.homeName) : default;
            if (p.GetLord() is Lord lord)
                foreach (IncidentContext ctx in LivingWorldComponent.Instance.contexts)
                    if (ctx.lordId == lord.loadID && ctx.originId >= 0)
                        return ctx.factionId == faction.loadID ? (faction, ctx.originId, ctx.originName) : default;
            if (LivingWorldComponent.Instance.lw_downed?.Find(d => d.pawnId == p.thingIDNumber && d.factionId == faction.loadID) is { } downed)
                return (faction, downed.townId, downed.townName);
            var town = p.MapHeld == null ? null : Bridge.NearestSettlement(faction, p.MapHeld.Tile);
            return town == null ? default : (faction, town.ID, town.Label);
        }

        /// <summary>A known person who joined the colony, was banished and is arrested before they left the map: nobody's any more, so they are their own
        /// people's again, and a prisoner like any other of them. Only of a people hostile to the colony: for one at peace the game has counted no capture by now, and friends
        /// would pay a ransom.</summary>
        internal static void Notify_CastOutArrested(Pawn p)
        {
            if (p.Faction != null || p.IsWildMan() || Figures.Of(p) is not { status: FigureStatus.Joined } f) return;
            Faction people = LivingWorldComponent.Instance.FactionById(f.factionId);
            if (people is not { defeated: false } || !people.HostileTo(Faction.OfPlayer) || !FactionState.IsSimulated(people)) return;
            f.status = FigureStatus.Active;
            p.SetFaction(people);
        }

        /// <summary>They fall out of their group (down, or out of their mind) and stay on the map: keep the town, a capture may come later.</summary>
        internal static void Notify_LeftBehind(Pawn p, Lord lord)
        {
            if (!Hostages.EntryAllowed || p?.Faction == null || !p.RaceProps.Humanlike || p.GetLord() != lord
                || Bridge.ContextOf(lord) is not { originId: >= 0 } ctx || ctx.factionId != p.Faction.loadID) return;
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            comp.lw_downed ??= new List<DownedRecord>();
            comp.lw_downed.RemoveAll(d => d.pawnId == p.thingIDNumber);
            comp.lw_downed.Add(new DownedRecord { pawnId = p.thingIDNumber, factionId = ctx.factionId, townId = ctx.originId, townName = ctx.originName });
        }

        private static void ForgetDowned(LivingWorldComponent comp, System.Predicate<DownedRecord> over)
        {
            comp.lw_downed?.RemoveAll(over);
            if (comp.lw_downed is { Count: 0 }) comp.lw_downed = null;
        }

        /// <summary>Alive, on a map and still of the people they came with.</summary>
        private static bool StillHere(DownedRecord d)
        {
            foreach (Map map in Find.Maps)
                foreach (Pawn p in map.mapPawns.AllPawns)
                    if (p.thingIDNumber == d.pawnId) return !p.Dead && p.Faction?.loadID == d.factionId;
            return false;
        }

        internal static void Notify_Captured(Pawn p, (Faction faction, int id, string label) origin)
        {
            Faction faction = origin.faction;
            if (!Hostages.EntryAllowed || faction == null || p?.Faction != faction || RecordOf(p) != null || Homeward.TripOf(p) is { Leaving: true }) return;
            var home = Commissions.IssuerTown(origin.id, faction);
            var r = new PrisonerRecord
            {
                pawn = p, factionId = faction.loadID, homeId = origin.id, homeName = origin.label ?? home?.Label ?? "?",
                name = p.Name?.ToStringShort ?? p.LabelShort, capturedTick = Find.TickManager.TicksGame, lw_faith = Faiths.KeyOf(p.Ideo),
                lw_kind = Hostages.Classify(p, faction, home),
            };
            LivingWorldComponent.Instance.prisoners.Add(r);
            FaithSpread.StopPreaching(p);
            ForgetDowned(LivingWorldComponent.Instance, d => d.pawnId == p.thingIDNumber);
            string key = Hostages.CaptureMessageKey(r);
            if (key != null)
            {
                r.lw_since = r.capturedTick;
                MessageLines.Send(key.Translate(p.Named("PAWN"), Hostages.KindLabel(r).Named("KIND"), r.homeName.Named("HOME"), faction.Name.Named("FACTION")), p, MessageTypeDefOf.NeutralEvent);
            }
            else if (Figures.Of(p) == null) // a figure's capture has its own entry
            {
                // Mention the possible ransom before the player decides whether to keep them; not when nobody could pay one.
                ChronicleEventDef def = LWChronicleDefOf.LW_PrisonerTaken;
                string text = def.text.Formatted(Faction.OfPlayer.Name.Named("COLONY"), r.name.Named("NAME"), r.homeName.Named("HOME"), faction.Name.Named("FACTION")).Resolve();
                if (AskedFor(r) && RansomTown(r, faction) != null && RansomFor(LivingWorldComponent.Instance, r, faction, Hostages.RansomFactor(r)) >= RansomMin)
                    text += " " + "LW_PrisonerTaken_Ransom".Translate().Resolve();
                LivingWorldComponent.Instance.chronicle.RecordIfAvailable(def, text, faction, tile: p.MapHeld?.Tile, silent: true);
            }
            else if (AskedFor(r)) MessageLines.Send("LW_PrisonerFrom".Translate(p.Named("PAWN"), r.homeName.Named("HOME"), faction.Name.Named("FACTION")), p, MessageTypeDefOf.NeutralEvent);
            Bounties.Notify_Captured(r);
        }

        /// <summary>Their people never ask for a minor; one who was a hostage in an older save stays one.</summary>
        private static bool AskedFor(PrisonerRecord r) => r.lw_kind >= HostageKind.Warlord || Figures.Grown(r.pawn);

        internal static PrisonerRecord DeathRecordAtEntry(Pawn p) =>
            p?.health?.Dead == false && p.IsPrisonerOfColony && Hostages.EntryAllowed ? RecordOf(p) : null;

        internal static void MarkDeathInCaptivity(Pawn p, PrisonerRecord record)
        {
            if (p.IsPrisonerOfColony && Hostages.EntryAllowed && RecordOf(p) == record)
                record.diedCaptive = true;
        }

        public static void DailyCheck(LivingWorldComponent comp)
        {
            int now = Find.TickManager.TicksGame;
            for (int i = comp.prisoners.Count - 1; i >= 0; i--)
            {
                PrisonerRecord r = comp.prisoners[i];
                Faction f = comp.FactionById(r.factionId);
                Pawn p = r.pawn;
                // A dead captive's pawn may be discarded already (a world pawn pass after the cremation): it still died in captivity.
                if (p != null && p.Dead && f != null)
                {
                    Drop(comp, r, f, HostageEnd.Died, r.diedCaptive ? DiedInCaptivity(comp, r, f) : null);
                    continue;
                }
                if (p == null || p.Discarded || f == null)
                {
                    Drop(comp, r, f, HostageEnd.Lost);
                    continue;
                }
                if (p.IsPrisonerOfColony)
                {
                    // Left the map as a prisoner (an older save, or a patch that missed it): they escaped.
                    if (EscapedNow(p))
                    {
                        Notify_Escaped(p);
                        continue;
                    }
                    bool due = Hostages.CountingFor(f) == r
                        ? Hostages.OfferDue(r, f, now)
                        : !r.offered && AskedFor(r) && !f.defeated && p.SpawnedOrAnyParentSpawned && p.MapHeld?.IsPlayerHome == true
                          && (TestOfferNow || now - r.capturedTick >= GenDate.TicksPerDay * OfferAfterDays);
                    if (due && RansomTown(r, f) != null) OfferRansom(comp, r, f);
                    continue;
                }
                // Not a prisoner and alive: taken, sold, joined the colony (their roots take over), or set free.
                HostageEnd end = PawnUtility.IsKidnappedPawn(p) ? HostageEnd.Lost
                    : p.Faction == f ? HostageEnd.Released
                    : p.Faction == Faction.OfPlayer ? (p.IsSlave ? HostageEnd.Enslaved : HostageEnd.Joined)
                    : p.Faction == null ? HostageEnd.Sold : HostageEnd.Lost;
                if (end == HostageEnd.Released) Released(comp, r, f);
                Drop(comp, r, f, end);
            }
            if (comp.lw_downed != null) ForgetDowned(comp, d => !StillHere(d));
            Hostages.DailyCheck(comp);
        }

        /// <summary>The town that asks for the prisoner and takes them in: their own while it is their people's, for a hostage then the
        /// nearest open one of their people, as for a rescue; null: nobody asks.</summary>
        internal static Settlement RansomTown(PrisonerRecord r, Faction f)
        {
            Settlement home = Commissions.IssuerTown(r.homeId, f);
            if (home != null || f == null || !Hostages.IsHostage(r)) return home;
            PlanetTile tile = r.pawn.Tile;
            Settlement best = null;
            float bestD = float.MaxValue;
            foreach (Settlement s in Find.WorldObjects.Settlements)
            {
                if (s.Faction != f || Territory.LayerOf(s.Tile) != Territory.LayerOf(tile) || Commissions.IssuerTown(s.ID, f) == null ||
                    Sickness.Shut(s.GetComponent<CompSettlementLife>())) continue;
                float d = Find.WorldGrid.ApproxDistanceInTiles(s.Tile, tile);
                if (d >= bestD) continue;
                bestD = d;
                best = s;
            }
            return best;
        }

        /// <summary>The town of the offer that lies open: the one its letter named while it could still ask, else <see cref="RansomTown"/>.</summary>
        internal static Settlement AskingTown(PrisonerRecord r, Faction f) =>
            Commissions.IssuerTown(r.lw_ransomTown, f) is { } named && (named.ID == r.homeId || !Sickness.Shut(named.GetComponent<CompSettlementLife>())) ? named : RansomTown(r, f);

        /// <summary>The town the letter comes from; null: the asker fell or shut its gates and no other can pay in its place.</summary>
        private static string Sender(PrisonerRecord r, Faction f) => AskingTown(r, f) is { } town ? town.ID != r.homeId ? town.Label : r.homeName : null;

        internal static bool NobodyPays(Pawn prisoner, Faction f) => RecordOf(prisoner) is PrisonerRecord r && AskingTown(r, f) == null;

        /// <summary>A people that can spare less silver than this asks for nobody.</summary>
        private const int RansomMin = 50;

        /// <summary>Silver their people would pay: worth and rank of the captive, what the treasury can spare.</summary>
        public static int RansomFor(LivingWorldComponent comp, PrisonerRecord r, Faction f, float factor = 1f)
        {
            float worth = r.pawn.MarketValue * 0.6f;
            if (Figures.Of(r.pawn) is { OnceHeld: false }) worth *= 2.5f; // a known merchant or warlord
            if (f.leader == r.pawn) worth *= 5f;
            worth *= factor; // before the treasury's and the silver cap
            float treasury = comp.StateFor(f)?.treasury ?? 0f;
            return Mathf.RoundToInt(Mathf.Clamp(Mathf.Min(worth, treasury * 0.3f), 0f, 5000f) / 10f) * 10;
        }

        internal static TaggedString HostageText(PrisonerRecord r, Faction f, int amount, bool peace)
        {
            NamedArgument faction = f.NameColored.Named("FACTION"), home = r.homeName.Named("HOME"), pawn = r.pawn.Named("PAWN");
            string town = Sender(r, f);
            NamedArgument sender = town.Named("HOME");
            NamedArgument kind = Hostages.KindLabel(r).Named("KIND");
            TaggedString text = town == null ? amount > 0 ? "LW_HostageOfferNobody".Translate(faction, pawn, amount.Named("AMOUNT")) : "LW_HostageOfferNobodyNoSilver".Translate(faction, pawn)
                : amount > 0 ? "LW_HostageOfferText".Translate(sender, faction, pawn, kind, amount.Named("AMOUNT")) : "LW_HostageOfferNoSilver".Translate(sender, faction, pawn, kind);
            if (peace) text += "LW_HostageOfferPeace".Translate(faction, pawn);
            bool counting = Hostages.CountingFor(f) == r;
            if (counting && Hostages.ShieldWorks(f)) text += "LW_HostageOfferShield".Translate(home, pawn);
            int rescue = Hostages.RescuePending(r) ? Find.TickManager.TicksGame : Hostages.EarliestRescueTick(r);
            if (counting && rescue >= 0 && f.HostileTo(Faction.OfPlayer))
            {
                int left = rescue - Find.TickManager.TicksGame;
                text += left > 0 ? "LW_HostageOfferRescue".Translate(faction, pawn, left.ToStringTicksToPeriod(allowSeconds: false).Named("ETA"))
                    : "LW_HostageOfferRescueSoon".Translate(faction, pawn);
            }
            return text;
        }

        /// <summary>The letter for a prisoner who does not count.</summary>
        internal static TaggedString RansomText(PrisonerRecord r, Faction f, int amount)
        {
            NamedArgument faction = f.NameColored.Named("FACTION"), pawn = r.pawn.Named("PAWN"), silver = amount.Named("AMOUNT");
            return Sender(r, f) is string town ? "LW_RansomText".Translate(faction, town.Named("HOME"), pawn, silver) : "LW_RansomNobodyText".Translate(faction, pawn, silver);
        }

        /// <summary>Only someone whose kind never counts is asked for just once; a warlord or a ruler's kin may come to count later, and is asked for again.</summary>
        internal static TaggedString WaitsText(PrisonerRecord r) => (r.lw_kind == HostageKind.None ? "LW_RansomAskedOnce" : "LW_RansomWaits").Translate(OfferDays.Named("DAYS"));

        private static void OfferRansom(LivingWorldComponent comp, PrisonerRecord r, Faction f)
        {
            bool counting = Hostages.CountingFor(f) == r;
            int amount = RansomFor(comp, r, f, Hostages.RansomFactor(r));
            // The counting hostage's people also offer peace for their return, if peace is theirs to make.
            bool peace = counting && f.HostileTo(Faction.OfPlayer) && f.HasGoodwill && !f.def.permanentEnemy && !PlayerDiplomacy.PeaceCapped(f);
            if (amount < RansomMin)
            {
                if (!peace) return; // they cannot (or will not) pay for this one
                amount = 0;
            }
            // A broke faction is not asked yet: leave the offer due so a later treasury can answer it.
            r.offered = true;
            r.lw_ransomTown = RansomTown(r, f)?.ID ?? -1;
            if (counting) Hostages.Notify_Offered(r, Find.TickManager.TicksGame,
                amount > 0 && amount == RansomFor(comp, r, f, Tuning.T.hostageRansomMaxFactor));
            StatOffers++;
            var letter = (ChoiceLetter_Ransom)LetterMaker.MakeLetter(LWLetterDefOf.LW_RansomOffer);
            if (counting)
            {
                letter.Label = "LW_HostageOfferLabel".Translate(r.name, f.NameColored.Named("FACTION"));
                letter.Text = HostageText(r, f, amount, peace);
            }
            else
            {
                letter.Label = "LW_RansomLabel".Translate(r.name);
                letter.Text = RansomText(r, f, amount);
            }
            letter.Text += WaitsText(r);
            letter.lookTargets = r.pawn;
            letter.relatedFaction = f;
            letter.prisoner = r.pawn;
            letter.amount = amount;
            letter.peace = peace;
            letter.captured = r.capturedTick;
            letter.StartTimeout(GenDate.TicksPerDay * OfferDays);
            Find.LetterStack.ReceiveLetter(letter);
        }

        /// <summary>Ransom accepted: silver to the colony and the prisoner goes home to their town's garrison; only for a
        /// prisoner of the letter's captivity, spawned in the colony's cells at home.</summary>
        public static void AcceptRansom(Pawn prisoner, int amount, int captured = -1) =>
            TryAcceptRansom(prisoner, amount, captured);

        internal static OfferResult TryAcceptRansom(Pawn prisoner, int amount, int captured = -1)
        {
            if (!Hostages.EntryAllowed || LivingWorldMod.PreparingForRemoval || amount <= 0 || prisoner == null ||
                RecordOf(prisoner) is not PrisonerRecord r) return OfferResult.Moot;
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Faction f = comp.FactionById(r.factionId);
            Settlement town = AskingTown(r, f);
            if (town == null || prisoner.Faction != f ||
                comp.ExistingStateFor(f) is not FactionState fs || !(fs.treasury >= amount)) return OfferResult.Moot;
            string blocked = Hostages.ReturnBlocked(prisoner, captured);
            if (blocked != null) return blocked == "LW_RansomNotHere" && Hostages.InCustody(r)
                ? OfferResult.Retry : OfferResult.Moot;
            if (prisoner.Map.Disposed || !Find.Maps.Contains(prisoner.Map)) return OfferResult.Moot;
            if (!Commissions.PaySilver(prisoner.Map, amount))
            {
                MessageLines.Send("LW_Audit_Room".Translate(), MessageTypeDefOf.RejectInput, historical: false);
                return OfferResult.Retry;
            }
            fs.treasury -= amount;
            Drop(comp, r, f, HostageEnd.Ransomed); // close the offer before callbacks or a second click
            TheyRememberCompat.Known(prisoner);
            f.TryAffectGoodwillWith(Faction.OfPlayer, 5, canSendMessage: false);
            ChronicleEntry paid = Record(comp, LWChronicleDefOf.LW_PrisonerRansomed, r, f, amount);
            Homeward.Part("known person", () => Figures.RegisterOnceHeld(r, f, FigureRole.Ransomed, amount, paid, town)); // before they may be home at once
            Homeward.SendOff(r, f, town, HomewardReason.Ransomed);
            return OfferResult.Done;
        }

        /// <summary>Why a ransom can no longer be taken; asked after <see cref="TryAcceptRansom"/>, which changed nothing then.</summary>
        internal static string MootReason(Pawn prisoner, int captured)
        {
            string key = RecordOf(prisoner) is not PrisonerRecord r || Hostages.ReturnBlocked(prisoner, captured) != null ? "LW_Moot_Prisoner"
                : LivingWorldComponent.Instance.FactionById(r.factionId) is var f && AskingTown(r, f) == null ? (Commissions.IssuerTown(r.lw_ransomTown, f) == null ? "LW_Moot_Town" : "LW_Moot_Gates")
                : "LW_Moot_Silver";
            return key.Translate().Resolve();
        }

        /// <summary>The record is over (the prisoner died, left, was sold or went home): what hostages make of it, then removal.</summary>
        internal static void Drop(LivingWorldComponent comp, PrisonerRecord r, Faction f, HostageEnd end, ChronicleEntry entry = null)
        {
            if (end == HostageEnd.Enslaved && Roots.Of(r.pawn) is { } root)
            {
                root.arrivalFaith = r.lw_faith;
                root.capturedTick = r.capturedTick;
            }
            try
            {
                Hostages.Notify_Ended(comp, r, f, end, entry);
            }
            catch (System.Exception e)
            {
                LWLog.Error($"hostage end ({end}): {e}");
            }
            Bounties.Notify_CaptivityEnded(r, end);
            comp.prisoners.Remove(r);
        }

        /// <summary>A prisoner who left the map unreleased and is now in the world's hands, not in a caravan, a pod, a
        /// kidnapper's or a quest's keeping.</summary>
        internal static bool EscapedNow(Pawn p) =>
            p != null && p.IsPrisonerOfColony && p.IsWorldPawn() && p.MapHeld == null && !p.IsCaravanMember() && !PawnUtility.IsTravelingInTransportPodWorldObject(p)
            && !PawnUtility.IsKidnappedPawn(p) && !p.teleporting && !p.IsBorrowedByAnyFaction() && !Find.QuestManager.IsReservedByAnyQuest(p);

        /// <summary>They got away: no release credit (nobody let them go), and vanilla's later redress has nothing to clear.</summary>
        internal static void Notify_Escaped(Pawn p)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            PrisonerRecord r = RecordOf(p);
            if (r == null) return;
            p.guest.SetGuestStatus(null);
            Faction f = comp.FactionById(r.factionId);
            Drop(comp, r, f, HostageEnd.Escaped);
            Homeward.Part("known person", () => Figures.RegisterOnceHeld(r, f, FigureRole.Escaped, entry: r.leftEntry));
        }

        /// <summary>The colony sells the prisoner (before vanilla clears their guest status).</summary>
        internal static void Notify_Sold(Pawn p)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            PrisonerRecord r = RecordOf(p);
            if (r != null) Drop(comp, r, comp.FactionById(r.factionId), HostageEnd.Sold);
        }

        /// <summary>The colony handed the prisoner to their own people: set free, and one of theirs again (vanilla's trade leaves them
        /// without a faction, its drop pod gift leaves them the colony's prisoner).</summary>
        internal static void Notify_GivenBack(PrisonerRecord r)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Pawn p = r.pawn;
            if (p == null || p.Dead || !comp.prisoners.Contains(r) || comp.FactionById(r.factionId) is not Faction f) return;
            if (p.IsPrisonerOfColony) p.guest.SetGuestStatus(null);
            if (p.Faction != f) p.SetFaction(f);
            Released(comp, r, f);
            Drop(comp, r, f, HostageEnd.Released);
        }

        private static ChronicleEntry DiedInCaptivity(LivingWorldComponent comp, PrisonerRecord r, Faction f)
        {
            FactionState fs = comp.StateFor(f);
            Diplomacy.AddGrudge(fs, Faction.OfPlayer, 25f, "LW_Grudge_PrisonerDied".Translate(r.name).Resolve());
            if (Commissions.IssuerTown(r.homeId, f)?.GetComponent<CompSettlementLife>() is CompSettlementLife home)
                home.fame = Mathf.Clamp(home.fame - 0.3f, -1f, 1f);
            SetNews(r, CaptiveNews.Executed);
            return Record(comp, LWChronicleDefOf.LW_PrisonerDied, r, f, 0);
        }

        /// <summary>Set free and home the same day: the town's part and the colony's.</summary>
        private static void Released(LivingWorldComponent comp, PrisonerRecord r, Faction f)
        {
            WelcomedHome(r.pawn, Commissions.IssuerTown(r.homeId, f), f, r.capturedTick, r.lw_faith);
            ReleasedByColony(comp, r, f);
        }

        /// <summary>The town's part of a release, the day the person is there: the faith they carry, their place among the town's people
        /// (only while they are still of those people), fame and the news visitors retell.</summary>
        internal static void WelcomedHome(Pawn p, Settlement town, Faction f, int capturedTick, string faith)
        {
            if (town != null)
            {
                // Whoever has changed sides on the way out does not come home.
                if (p.Faction == f)
                {
                    Homeward.Part("faith", () => FaithSpread.CameHome(p, town, capturedTick, faith));
                    // They may come back one day (Figures: a freed captive of their town).
                    Homeward.Part("known person", () => Figures.RegisterFreed(p, town, p.MapHeld));
                }
                if (town.GetComponent<CompSettlementLife>() is CompSettlementLife home) home.fame = Mathf.Clamp(home.fame + 0.2f, -1f, 1f);
            }
            Homeward.Part("news", () => SetNews(town?.ID ?? -1, f, CaptiveNews.Released));
        }

        /// <summary>The colony's part of a release, the day it lets them go: the grudge eased, the line in the Chronicle.</summary>
        private static void ReleasedByColony(LivingWorldComponent comp, PrisonerRecord r, Faction f)
        {
            Diplomacy.AddGrudge(comp.StateFor(f), Faction.OfPlayer, -10f, "LW_Grudge_PrisonerReleased".Translate(r.name).Resolve());
            Record(comp, LWChronicleDefOf.LW_PrisonerReleased, r, f, 0, r.lw_farewell);
        }

        /// <summary>A released prisoner has just left the map (Story/Homeward.cs): the record ends now, against its own people, before the
        /// daily step could read a changed faction as a loss. Walking: the town's part waits for the arrival.</summary>
        internal static void ReleasedAtEdge(LivingWorldComponent comp, PrisonerRecord r, Faction f, bool walking)
        {
            if (walking) ReleasedByColony(comp, r, f);
            else Released(comp, r, f);
            Drop(comp, r, f, HostageEnd.Released);
        }

        internal static void SetNews(PrisonerRecord r, CaptiveNews news) => SetNews(r.homeId, LivingWorldComponent.Instance.FactionById(r.factionId), news);

        internal static void SetNews(int homeId, Faction f, CaptiveNews news)
        {
            if (Commissions.IssuerTown(homeId, f)?.GetComponent<CompSettlementLife>() is not CompSettlementLife home) return;
            home.captiveNews = news;
            home.captiveNewsTick = Find.TickManager.TicksGame;
        }

        internal static ChronicleEntry Record(LivingWorldComponent comp, ChronicleEventDef def, PrisonerRecord r, Faction f, int silver, string more = null) =>
            comp.chronicle.Record(def, def.text.Formatted(r.name.Named("NAME"), r.homeName.Named("HOME"), (f?.Name ?? "?").Named("FACTION"),
                Faction.OfPlayer.Name.Named("COLONY"), silver.Named("SILVER")).Resolve() + (more.NullOrEmpty() ? "" : " " + more), Faction.OfPlayer, f, Commissions.IssuerTown(r.homeId, f));
    }

    /// <summary>Pay the ransom (they go home), accept peace for their return (a hostage's people at war), or keep them.</summary>
    public class ChoiceLetter_Ransom : ChoiceLetter
    {
        public Pawn prisoner;
        /// <summary>0: they cannot pay (only peace is on offer).</summary>
        public int amount;
        /// <summary>Peace for their return is on offer too; the captivity this offer is for (the record's capturedTick;
        /// -1: an older letter, not checked).</summary>
        public bool peace;
        public int captured = -1;

        internal void RefreshWarning()
        {
            if (ArchivedOnly || !Hostages.EntryAllowed || prisoner == null || relatedFaction == null
                || Prisoners.RecordOf(prisoner) is not { } r || r.lw_offers == 0 && r.lw_ransomTown < 0 || r.factionId != relatedFaction.loadID
                || captured >= 0 && r.capturedTick != captured) return;
            Text = r.lw_offers > 0 ? Prisoners.HostageText(r, relatedFaction, amount, peace) + "LW_RansomWaits".Translate(Prisoners.OfferDays.Named("DAYS"))
                : Prisoners.RansomText(r, relatedFaction, amount) + Prisoners.WaitsText(r);
        }

        public override void OpenLetter()
        {
            RefreshWarning();
            base.OpenLetter();
        }

        protected override string GetMouseoverText()
        {
            RefreshWarning();
            return base.GetMouseoverText();
        }

        public override IEnumerable<DiaOption> Choices
        {
            get
            {
                if (ArchivedOnly || !Hostages.EntryAllowed || LivingWorldMod.PreparingForRemoval)
                {
                    yield return Option_Close;
                    yield break;
                }
                string blocked = Hostages.ReturnBlocked(prisoner, captured);
                if (amount > 0 || !peace)
                {
                    var accept = new DiaOption("LW_RansomAccept".Translate(amount))
                    {
                        action = () =>
                        {
                            if (ArchivedOnly || TimeoutPassed) return;
                            VisitorPleas.Resolve(this, Prisoners.TryAcceptRansom(prisoner, amount, captured), () => Prisoners.MootReason(prisoner, captured));
                        },
                        resolveTree = true,
                    };
                    if (blocked != null) accept.Disable(blocked.Translate());
                    else if (Prisoners.NobodyPays(prisoner, relatedFaction)) accept.Disable("LW_RansomNobodyNow".Translate());
                    yield return accept;
                }
                if (peace)
                {
                    var option = new DiaOption("LW_HostagePeaceAccept".Translate(prisoner?.Name?.ToStringShort ?? prisoner?.LabelShort ?? "?"))
                    {
                        action = () =>
                        {
                            if (ArchivedOnly || TimeoutPassed || !Hostages.EntryAllowed || LivingWorldMod.PreparingForRemoval) return;
                            Hostages.AcceptPeace(prisoner, captured);
                            Find.LetterStack.RemoveLetter(this);
                        },
                        resolveTree = true,
                    };
                    string why = blocked != null ? blocked.Translate().Resolve() : PeaceDisabledReason();
                    if (why != null) option.Disable(why);
                    yield return option;
                }
                yield return Option_Reject;
                yield return Option_Postpone;
            }
        }

        /// <summary>Why peace for this hostage cannot be taken now (null: it can): off, another of their people counts
        /// more, or the faction cannot make peace.</summary>
        private string PeaceDisabledReason()
        {
            Faction f = relatedFaction;
            if (!Hostages.Active || f == null) return "LW_HostagePeaceBlocked".Translate((f?.NameColored ?? "?").Named("FACTION"), prisoner.Named("PAWN")).Resolve();
            if (Hostages.CountingFor(f)?.pawn != prisoner) return "LW_HostagePeaceNotCounting".Translate().Resolve();
            return Hostages.PeaceOpen(f, out string reason) ? null : reason;
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_References.Look(ref prisoner, "prisoner");
            Scribe_Values.Look(ref amount, "amount");
            Scribe_Values.Look(ref peace, "lw_peace");
            Scribe_Values.Look(ref captured, "lw_captured", -1);
        }
    }

    [HarmonyPatch(typeof(Pawn_GuestTracker), nameof(Pawn_GuestTracker.SetGuestStatus))]
    internal static class Patch_GuestTracker_Enslaving
    {
        public static void Prefix(Pawn ___pawn, GuestStatus guestStatus, Faction newHost, out PrisonerRecord __state)
        {
            __state = null;
            if (guestStatus != GuestStatus.Slave || !Hostages.EntryAllowed || newHost != Faction.OfPlayerSilentFail) return;
            if (Prisoners.RecordOf(___pawn) is not { enslaving: false } r) return;
            __state = r;
            r.enslaving = true;
        }

        // SetFaction has now made the root and SetGuestStatus has finished marking the pawn a slave.
        public static void Postfix(Pawn ___pawn, GuestStatus guestStatus, Faction newHost, PrisonerRecord __state)
        {
            if (__state == null && guestStatus == GuestStatus.Slave && Current.ProgramState == ProgramState.Playing
                && Hostages.EntryAllowed && newHost == Faction.OfPlayerSilentFail)
                Roots.Of(___pawn)?.RecordSlaveArrival();
        }

        public static void Finalizer(PrisonerRecord __state)
        {
            if (__state != null) __state.enslaving = false;
        }
    }

    [HarmonyPatch(typeof(Pawn_GuestTracker), nameof(Pawn_GuestTracker.SetGuestStatus))]
    public static class Patch_GuestTracker_SetGuestStatus_Prisoners
    {
        public static void Prefix(Pawn_GuestTracker __instance, Faction newHost, GuestStatus guestStatus, Pawn ___pawn,
            out (Pawn pawn, Pawn_GuestTracker tracker, bool alreadyPrisoner, bool released,
                (Faction faction, int id, string label) origin) __state)
        {
            __state = default;
            if (!Hostages.EntryAllowed || LivingWorldMod.PreparingForRemoval || __instance == null || ___pawn?.guest != __instance || newHost == null || newHost != Faction.OfPlayerSilentFail
                || guestStatus != GuestStatus.Prisoner || Current.ProgramState != ProgramState.Playing) return;
            Prisoners.Notify_CastOutArrested(___pawn);
            __state = (___pawn, __instance, __instance.HostFaction == newHost && __instance.IsPrisoner, __instance.Released, Prisoners.CaptureOrigin(___pawn));
        }

        public static void Postfix(Pawn_GuestTracker __instance, Faction newHost, GuestStatus guestStatus, Pawn ___pawn,
            (Pawn pawn, Pawn_GuestTracker tracker, bool alreadyPrisoner, bool released,
                (Faction faction, int id, string label) origin) __state)
        {
            if (__instance == null || __instance != __state.tracker || ___pawn == null || ___pawn != __state.pawn
                || ___pawn.guest != __instance || Current.ProgramState != ProgramState.Playing
                || newHost == null || newHost != Faction.OfPlayerSilentFail || guestStatus != GuestStatus.Prisoner
                || __instance.HostFaction != newHost || !__instance.IsPrisoner) return;
            // Even a prisoner of the same host can be arrested again while walking out.
            if (!__instance.Released && (!__state.alreadyPrisoner || __state.released))
                Homeward.Notify_Interrupted(___pawn, fell: false);
            if (!__state.alreadyPrisoner) Prisoners.Notify_Captured(___pawn, __state.origin);
        }
    }

    /// <summary>A prisoner who walks off the map unreleased goes to the world still the colony's prisoner (vanilla clears
    /// that only in a later redress): they escaped, and nobody released them.</summary>
    [HarmonyPatch(typeof(Pawn), nameof(Pawn.ExitMap))]
    public static class Patch_Pawn_ExitMap_Prisoners
    {
        public static void Prefix(Pawn __instance, out bool __state)
        {
            __state = false;
            try
            {
                __state = Hostages.EntryAllowed && __instance.IsPrisonerOfColony && __instance.guest != null && !__instance.guest.Released;
            }
            catch (System.Exception e)
            {
                LWLog.Error("prisoner exit: " + e);
            }
        }

        public static void Postfix(Pawn __instance, bool __state)
        {
            if (!__state) return;
            try
            {
                if (Prisoners.EscapedNow(__instance)) Prisoners.Notify_Escaped(__instance);
            }
            catch (System.Exception e)
            {
                LWLog.Error("prisoner escape: " + e);
            }
        }
    }

    /// <summary>The colony sells a prisoner: their record ends here, before vanilla's guest-status clearing (a sold
    /// hostage is no release, and their figure is gone). Vanilla gives a caravan's gifts the same way: a prisoner handed to their own
    /// people is no sale to slavers for vanilla either (GuestUtility.IsSellingToSlavery), and goes free.</summary>
    [HarmonyPatch(typeof(Pawn), nameof(Pawn.PreTraded))]
    public static class Patch_Pawn_PreTraded_Prisoners
    {
        public static void Prefix(Pawn __instance, TradeAction action, ITrader trader, out PrisonerRecord __state)
        {
            __state = null;
            if (action != TradeAction.PlayerSells || !Hostages.EntryAllowed) return;
            try { Wards.Notify_Sold(__instance, trader?.Faction); }
            catch (System.Exception e) { LWLog.Error("guest heir sold: " + e); }
            try
            {
                Leavers.Notify_OtherFate(__instance);
                if (trader?.Faction is Faction to && __instance.Faction == to && Prisoners.RecordOf(__instance) is PrisonerRecord r && r.factionId == to.loadID) __state = r;
                else Prisoners.Notify_Sold(__instance);
            }
            catch (System.Exception e)
            {
                LWLog.Error("prisoner sold: " + e);
            }
        }

        public static void Postfix(PrisonerRecord __state, bool __runOriginal)
        {
            if (!__runOriginal || __state == null) return;
            try
            {
                Prisoners.Notify_GivenBack(__state);
            }
            catch (System.Exception e)
            {
                LWLog.Error("prisoner given back: " + e);
            }
        }
    }

    /// <summary>A gift by drop pod: the prisoners in it who belong to the town's people go free.</summary>
    [HarmonyPatch(typeof(FactionGiftUtility), nameof(FactionGiftUtility.GiveGift), typeof(List<ActiveTransporterInfo>), typeof(Settlement))]
    public static class Patch_FactionGiftUtility_GiveGift_Prisoners
    {
        public static void Prefix(List<ActiveTransporterInfo> pods, Settlement giveTo, out List<(PrisonerRecord record, ThingOwner source)> __state)
        {
            __state = null;
            try
            {
                if (!Hostages.EntryAllowed || pods == null || giveTo?.Faction is not Faction to) return;
                foreach (ActiveTransporterInfo pod in pods)
                    for (int i = 0; i < pod.innerContainer.Count; i++)
                        if (pod.innerContainer[i] is Pawn p && p.Faction == to && p.IsPrisonerOfColony && Prisoners.RecordOf(p) is PrisonerRecord r && r.factionId == to.loadID)
                            (__state ??= new()).Add((r, pod.innerContainer));
            }
            catch (System.Exception e)
            {
                LWLog.Error("prisoner gift: " + e);
            }
        }

        public static void Postfix(List<(PrisonerRecord record, ThingOwner source)> __state, bool __runOriginal)
        {
            if (!__runOriginal || __state == null) return;
            foreach (var (record, source) in __state)
                try
                {
                    if (record.pawn != null && !source.Contains(record.pawn)) Prisoners.Notify_GivenBack(record);
                }
                catch (System.Exception e)
                {
                    LWLog.Error("prisoner given back: " + e);
                }
        }
    }
}
