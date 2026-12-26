using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>What the town has told the colony of a captive so far. Saved by name, append only.</summary>
    public enum TakenTold : byte { Nothing, Price, LastWord }

    /// <summary>One of the colony's people whom raiders carried off, and the town that holds them. The game's own list of the kidnapped owns the pawn; this only adds what the game does not know.</summary>
    public class TakenRecord : IExposable
    {
        public Pawn pawn;
        /// <summary>Whose list of the kidnapped the pawn is in.</summary>
        public int factionId = -1;
        public int townId = -1;
        public string townName;
        public int sinceTick;
        /// <summary>The ransom in silver, set once with the town's letter.</summary>
        public int price;
        public TakenTold told;
        /// <summary>The day they stay for good; -1 while no price is named.</summary>
        public int end = -1;
        /// <summary>Where the town stands. From there the captors look for their next one when it falls.</summary>
        public PlanetTile tile = PlanetTile.Invalid;
        /// <summary>The town's defenders fell, and they stand free on its map. Kept until they are off it: the game gives them back to the captors when it closes with them on it.</summary>
        public bool found;
        /// <summary>Since when the colony has had no home a captive could come to: the days stand still from then on. -1 while it has one.</summary>
        public int noHomeSince = -1;
        /// <summary>Nobody holds them any more, they only have no home to come to, and that is told.</summary>
        public bool freed;
        /// <summary>First check at which their town stopped taking part. Allow a day for it to come back.</summary>
        public int inactiveSince = -1;

        /// <summary><see cref="end"/>, moved on by the days that stand still.</summary>
        internal int EndAt(int now) => noHomeSince < 0 ? end : end + now - noHomeSince;

        public void ExposeData()
        {
            // A dead captive is still told of, on the next day.
            Scribe_References.Look(ref pawn, "pawn", saveDestroyedThings: Scribe.mode == LoadSaveMode.Saving && pawn is { Discarded: false, Dead: true });
            Scribe_Values.Look(ref factionId, "faction", -1);
            Scribe_Values.Look(ref townId, "town", -1);
            Scribe_Values.Look(ref townName, "townName");
            Scribe_Values.Look(ref sinceTick, "since");
            Scribe_Values.Look(ref price, "price");
            Scribe_Values.Look(ref told, "told");
            Scribe_Values.Look(ref end, "end", -1);
            Scribe_Values.Look(ref tile, "tile", PlanetTile.Invalid);
            Scribe_Values.Look(ref found, "found");
            Scribe_Values.Look(ref noHomeSince, "noHomeSince", -1);
            Scribe_Values.Look(ref freed, "freed");
            Scribe_Values.Look(ref inactiveSince, "inactiveSince", -1);
        }
    }

    /// <summary>
    /// A kidnapped colonist is held in the town the raid came from. Whoever has no such town (no raid of a simulated people, no carrier, a quest's
    /// lodger, the guest heir) has no record, and the game goes on with them alone.
    /// On day 3 the town names a price that stays, on day 30 it asks a last time, and on day 45 the captive becomes one of its people. Until then the
    /// game's own dice for that, which nobody hears of, are kept off.
    /// While the colony has no home on the planet nobody could pay, and the days stand still.
    /// When the town falls to an enemy of the colony, the captors take them along to their next one. They are free when it falls to anyone else, when
    /// the captors have no town left or make peace, and when its last defenders fall to the colony.
    /// </summary>
    public static class Taken
    {
        private const int AskDays = 3, TermDays = 45;
        /// <summary>How long can be paid after the letter, and after the last word.</summary>
        internal const int PayDays = TermDays - AskDays, LastDays = 15;
        internal const float PriceFactor = 1.2f;
        private const int PriceStep = 50;
        /// <summary>The game rolls for its captives on every multiple of this (KidnappedPawnsTracker.TryRecruitInterval).</summary>
        internal const int RollInterval = 15051;

        private static int Now => Find.TickManager.TicksGame;

        /// <summary>The days of a captive are counted. Not in a world whose history failed: it stands still, and the game goes on with its captives alone.</summary>
        private static bool DaysCount => Hostages.EntryAllowed && !WorldHistory.Failed && !LivingWorldComponent.Instance.historyFailed;

        internal static TakenRecord Of(Pawn p) => p == null ? null : LivingWorldComponent.Instance?.lw_taken?.Find(r => r.pawn == p);

        internal static bool HandlesRansom(Pawn pawn) =>
            Of(pawn) is { } r && (r.freed || DaysCount && Captive(LivingWorldComponent.Instance, r));

        private static bool Listed(LivingWorldComponent comp, TakenRecord r) =>
            comp.FactionById(r.factionId)?.kidnapped.KidnappedPawnsListForReading.Contains(r.pawn) == true;

        private static Settlement TownOf(LivingWorldComponent comp, TakenRecord r) => Commissions.IssuerTown(r.townId, comp.FactionById(r.factionId));

        /// <summary>Alive, one of the colony's, and on the captors' list.</summary>
        private static bool Captive(LivingWorldComponent comp, TakenRecord r) =>
            r.pawn is { Dead: false, Destroyed: false, Discarded: false } p && p.Faction == Faction.OfPlayer && Listed(comp, r);

        /// <summary>The town that holds them now. Null when nobody does: home, dead, one of the captors, or the town is gone or has changed hands and what
        /// becomes of them is not decided yet (<see cref="TickCheck"/>).</summary>
        internal static Settlement Holder(LivingWorldComponent comp, TakenRecord r) => !r.freed && Captive(comp, r) ? TownOf(comp, r) : null;

        /// <summary>The records that stand, with the town. Reads only.</summary>
        internal static IEnumerable<(TakenRecord record, Settlement town)> Held()
        {
            if (!Hostages.EntryAllowed || LivingWorldComponent.Instance is not { lw_taken: { } records } comp) yield break;
            foreach (TakenRecord r in records)
                if (Holder(comp, r) is { } town && town.Faction.HostileTo(Faction.OfPlayer)) yield return (r, town);
        }

        /// <summary>Those who are free and wait for the colony to have a home.</summary>
        private static IEnumerable<TakenRecord> Freed() =>
            Hostages.EntryAllowed && LivingWorldComponent.Instance is { lw_taken: { } records } comp ? records.Where(r => r.freed && Captive(comp, r)) : Enumerable.Empty<TakenRecord>();

        // ---- Carried off ----

        /// <summary>Before the game puts the pawn on the list: the raid that carries them off, null when there is nothing to record. Asked first because the quest of a lodger can end in the kidnapping.</summary>
        internal static IncidentContext RaidOf(Pawn pawn, Pawn kidnapper, Faction captor)
        {
            if (!DaysCount || pawn == null || captor == null) return null;
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            IncidentContext raid = kidnapper == null ? null : Bridge.ExitingContext(kidnapper);
            if (raid?.factionId != captor.loadID) raid = null;
            if (Of(pawn) is { } old && !Listed(comp, old) && (raid != null || !FoundWith(old, captor))) End(comp, old); // they came back unseen
            if (pawn.Faction != Faction.OfPlayer || !pawn.RaceProps.Humanlike || Wards.IsGuest(pawn) || pawn.IsQuestLodger()) return null;
            return raid;
        }

        private static bool FoundWith(TakenRecord r, Faction captor) => r.found && r.factionId == captor.loadID;

        internal static void Notify_Kidnapped(Pawn pawn, Faction captor, IncidentContext raid)
        {
            if (!Hostages.EntryAllowed || captor?.kidnapped.KidnappedPawnsListForReading.Contains(pawn) != true) return;
            if (Of(pawn) is { } known)
            {
                // The town's map closed with them on it, which the game tells of. The price and the days go on, and a last word is said again.
                if (!FoundWith(known, captor)) return;
                known.found = false;
                if (known.told == TakenTold.LastWord) known.told = TakenTold.Price;
                return;
            }
            if (raid == null || Commissions.IssuerTown(raid.originId, captor) is not { } town) return;
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            var r = new TakenRecord { pawn = pawn, factionId = captor.loadID, townId = town.ID, townName = town.Label, tile = town.Tile, sinceTick = Now };
            (comp.lw_taken ??= new List<TakenRecord>()).Add(r);
            WithdrawDemand(pawn);
            Record(comp, LWChronicleDefOf.LW_ColonistTaken, r, captor, town);
            Tell("LW_Taken_Now", r, town, town, MessageTypeDefOf.NeutralEvent);
        }

        /// <summary>The game took them off the list: ransomed by its own letter, or free in another way.</summary>
        internal static void Notify_Released(KidnappedPawnsTracker tracker, Pawn pawn)
        {
            if (pawn == freeing || Of(pawn) is not { } r) return;
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp.FactionById(r.factionId)?.kidnapped == tracker && !Listed(comp, r)) End(comp, r);
        }

        // ---- The days after ----

        internal static void DailyCheck(LivingWorldComponent comp)
        {
            if (comp.lw_taken == null || !Hostages.EntryAllowed) return;
            foreach (TakenRecord r in comp.lw_taken.ToArray())
                try { Step(comp, r); }
                catch (Exception e) { LWLog.ErrorOnce($"the day of pawn {r.pawn?.thingIDNumber}, held in {r.townName}, failed: {e}", Gen.HashCombineInt(0x4c570f01, r.pawn?.thingIDNumber ?? 0)); }
        }

        private static void Step(LivingWorldComponent comp, TakenRecord r)
        {
            if (Captive(comp, r))
            {
                Settlement holder = Follow(comp, r, out bool blocked);
                if (DaysRun(r, blocked) && holder != null) Wait(comp, r, holder);
                return;
            }
            if (r.found)
            {
                if (!StillThere(r)) End(comp, r);
                return;
            }
            Settlement town = TownOf(comp, r);
            // Who dies as a captive leaves no body; who came home unseen and died there does.
            if (r.pawn is { Dead: true, Corpse: null } && comp.FactionById(r.factionId) is { } captors)
            {
                MessageLines.Send(Words("LW_Taken_Died", r, r.townName, captors).Resolve(), town == null ? LookTargets.Invalid : town, MessageTypeDefOf.NegativeEvent);
                End(comp, r);
            }
            // The game's dice were quicker, or an earlier attempt broke off half way: nobody paid, and it is told all the same.
            else if (town != null && r.pawn is { Dead: false, Destroyed: false, Discarded: false } p && p.Faction == town.Faction) Stay(comp, r, town);
            else End(comp, r);
        }

        /// <summary>The days stand still while the gates are shut or the colony has no home.</summary>
        private static bool DaysRun(TakenRecord r, bool blocked)
        {
            if (blocked || HomeFor(0) == null)
            {
                if (r.noHomeSince < 0) r.noHomeSince = Now;
                return false;
            }
            if (r.end >= 0) r.end = r.EndAt(Now);
            r.noHomeSince = -1;
            return true;
        }

        /// <summary>Every step gives the days it names from today on, so after days without a check nobody stays unheard.</summary>
        private static void Wait(LivingWorldComponent comp, TakenRecord r, Settlement town)
        {
            switch (r.told)
            {
                case TakenTold.Nothing:
                    if (Now - r.sinceTick >= AskDays * GenDate.TicksPerDay) NamePrice(r, town);
                    return;
                case TakenTold.Price:
                    if (r.end - Now > LastDays * GenDate.TicksPerDay) return;
                    r.told = TakenTold.LastWord;
                    r.end = Now + LastDays * GenDate.TicksPerDay;
                    Offer(r, town);
                    return;
                default:
                    if (Now >= r.end && !town.HasMap) Stay(comp, r, town); // not while the colony fights for them there
                    return;
            }
        }

        private static void NamePrice(TakenRecord r, Settlement town)
        {
            r.price = Mathf.Max(PriceStep, Mathf.RoundToInt(r.pawn.MarketValue * PriceFactor / PriceStep) * PriceStep);
            r.told = TakenTold.Price;
            r.end = Now + PayDays * GenDate.TicksPerDay;
            Offer(r, town);
        }

        /// <summary>The letter that names the price, or says the last word in its place.</summary>
        private static void Offer(TakenRecord r, Settlement town)
        {
            WithdrawDemand(r.pawn);
            foreach (ChoiceLetter_TakenRansom old in LettersOf(r)) Find.LetterStack.RemoveLetter(old);
            var letter = (ChoiceLetter_TakenRansom)LetterMaker.MakeLetter(LWLetterDefOf.LW_TakenRansom);
            letter.captive = r.pawn;
            letter.since = r.sinceTick;
            letter.Label = Words(r.told == TakenTold.LastWord ? "LW_Taken_LastWordLabel" : "LW_Taken_PriceLabel", r, town);
            letter.Text = OfferText(r, town);
            letter.lookTargets = town;
            letter.relatedFaction = town.Faction;
            Find.LetterStack.ReceiveLetter(letter);
        }

        internal static TaggedString OfferText(TakenRecord r, Settlement town)
        {
            TaggedString text = Words(r.told == TakenTold.LastWord ? "LW_Taken_LastWord" : "LW_Taken_PriceText", r, town, OpenMatters.Left(r.EndAt(Now) - Now));
            if (r.noHomeSince >= 0 || Sickness.Shut(town.GetComponent<CompSettlementLife>()) || HomeFor(0) == null)
                text += "\n\n" + "LW_Taken_Paused".Translate();
            return text;
        }

        /// <summary>What the game's own roll does to a captive, on a day that was named twice, and told.</summary>
        private static void Stay(LivingWorldComponent comp, TakenRecord r, Settlement town)
        {
            Faction people = town.Faction;
            if (r.pawn.Faction != people) r.pawn.SetFaction(people);
            if (r.pawn.Faction != people) return; // still held: try again tomorrow
            people.kidnapped.KidnappedPawnsListForReading.Remove(r.pawn);
            End(comp, r);
            Figure known = Figures.RegisterFormer(r.pawn, town);
            Figures.AddDeed(known, Record(comp, LWChronicleDefOf.LW_ColonistStayed, r, people, town));
            Find.LetterStack.ReceiveLetter(Words("LW_Taken_StayedLabel", r, town), Words("LW_Taken_Stayed", r, town), LetterDefOf.NegativeEvent, town, people);
        }

        private static void End(LivingWorldComponent comp, TakenRecord r)
        {
            comp.lw_taken?.Remove(r);
            if (comp.lw_taken?.Count == 0) comp.lw_taken = null; // a save without captives carries no key
            foreach (ChoiceLetter_TakenRansom letter in LettersOf(r)) Find.LetterStack.RemoveLetter(letter);
        }

        private static List<ChoiceLetter_TakenRansom> LettersOf(TakenRecord r) =>
            Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_TakenRansom>().Where(l => l.captive == r.pawn).ToList();

        private static TaggedString Words(string key, TakenRecord r, Settlement town, string days = "") => Words(key, r, town.Label, town.Faction, days);

        private static TaggedString Words(string key, TakenRecord r, string town, Faction people, string days = "") => key.Translate(r.pawn.Named("PAWN"), town.Named("TOWN"),
            people.Name.Named("FACTION"), r.price.Named("AMOUNT"), days.Named("DAYS"));

        private static void Tell(string key, TakenRecord r, Settlement town, LookTargets at, MessageTypeDef type) =>
            MessageLines.Send(Words(key, r, town).Resolve(), at, type);

        /// <summary><paramref name="town"/>: null when it is gone.</summary>
        private static ChronicleEntry Record(LivingWorldComponent comp, ChronicleEventDef def, TakenRecord r, Faction people, Settlement town) =>
            comp.chronicle.Record(def, def.text.Formatted((r.pawn.Name?.ToStringFull ?? r.pawn.LabelShort).Named("NAME"), (town?.Label ?? r.townName).Named("TOWN"), people.Name.Named("FACTION"),
                Faction.OfPlayer.Name.Named("COLONY"), r.price.Named("SILVER")).Resolve(), Faction.OfPlayer, people, town, tile: town == null && r.tile.Valid ? r.tile : null, silent: true);

        // ---- The world moves ----

        /// <summary>Soon after a town fell or a peace was made: by then the new masters are friend or foe for good. Costs nothing while nobody is held.</summary>
        internal static void TickCheck(LivingWorldComponent comp)
        {
            if (comp.lw_taken == null || !Hostages.EntryAllowed) return;
            foreach (TakenRecord r in comp.lw_taken.ToArray())
                try
                {
                    if (Captive(comp, r))
                    {
                        if (DaysCount) WithdrawDemand(r.pawn);
                        Follow(comp, r, out bool blocked);
                        DaysRun(r, blocked);
                    }
                    else if (r.found && !StillThere(r)) End(comp, r);
                }
                catch (Exception e) { LWLog.ErrorOnce($"what becomes of pawn {r.pawn?.thingIDNumber}, held in {r.townName}, failed: {e}", Gen.HashCombineInt(0x4c570f07, r.pawn?.thingIDNumber ?? 0)); }
        }

        /// <summary>The town that holds a captive after what the world did. Null when they are free, or would be if there were a way home: that is tried again.</summary>
        private static Settlement Follow(LivingWorldComponent comp, TakenRecord r, out bool blocked)
        {
            blocked = false;
            Faction captors = comp.FactionById(r.factionId);
            if (r.freed)
            {
                Free(comp, r, captors, "LW_Taken_Returned", captors);
                return null;
            }
            Settlement town = TownOf(comp, r);
            blocked = Sickness.Shut(town?.GetComponent<CompSettlementLife>());
            if (blocked) return null;
            if (!captors.HostileTo(Faction.OfPlayer))
            {
                Free(comp, r, captors, "LW_Taken_FreedPeace", captors);
                return null;
            }
            Settlement next = town;
            if (town == null)
            {
                Faction owner = (LivingWorldComponent.WorldObjectById(r.townId) as Settlement)?.Faction;
                if (owner == captors && !captors.defeated)
                {
                    if (r.inactiveSince == -1) r.inactiveSince = Now;
                    if (Now - r.inactiveSince < GenDate.TicksPerDay) return null;
                }
                if (owner != null && owner != captors && !owner.HostileTo(Faction.OfPlayer))
                {
                    Free(comp, r, captors, "LW_Taken_FreedFriend", owner);
                    return null;
                }
                next = r.tile.Valid ? Kin.NearestOwnTown(r.tile, r.tile.Layer, r.townId, captors) : null;
                if (next == null)
                {
                    blocked = r.tile.Valid && Kin.NearestOwnTown(r.tile, r.tile.Layer, r.townId, captors, requireOpen: false) != null;
                    if (blocked) return null;
                    // A settlement in orbit takes no part in the simulation, and it is still theirs.
                    Free(comp, r, captors, owner == captors ? "LW_Taken_Released" : SettlementOps.SettlementCount(captors) > 0 ? "LW_Taken_FreedNoTown" : "LW_Taken_FreedFall", captors);
                    return null;
                }
            }
            if (town == null) Move(r, next);
            r.inactiveSince = -1;
            return next;
        }

        /// <summary>Still on the same list of the game's; price and days stay as they were.</summary>
        private static void Move(TakenRecord r, Settlement next)
        {
            string old = r.townName;
            (r.townId, r.townName, r.tile) = (next.ID, next.Label, next.Tile);
            foreach (ChoiceLetter_TakenRansom letter in LettersOf(r))
            {
                letter.Text = OfferText(r, next);
                letter.lookTargets = next;
            }
            MessageLines.Send((r.inactiveSince != -1 ? "LW_Taken_Relocated" : "LW_Taken_Moved").Translate(r.pawn.Named("PAWN"), old.Named("OLDTOWN"), next.Label.Named("TOWN"), next.Faction.Name.Named("FACTION")).Resolve(), next, MessageTypeDefOf.NeutralEvent);
        }

        private static void WithdrawDemand(Pawn pawn)
        {
            var letters = Find.LetterStack.LettersListForReading;
            for (int i = letters.Count - 1; i >= 0; i--)
                if (letters[i] is ChoiceLetter_RansomDemand demand && demand.kidnapped == pawn)
                    Find.LetterStack.RemoveLetter(demand);
        }

        /// <summary>Home at once, and nobody is paid.</summary>
        private static void Free(LivingWorldComponent comp, TakenRecord r, Faction captors, string key, Faction by)
        {
            WithdrawDemand(r.pawn);
            if (HomeFor(0) is not { } home)
            {
                if (r.freed) return;
                r.freed = true;
                foreach (ChoiceLetter_TakenRansom letter in LettersOf(r)) Find.LetterStack.RemoveLetter(letter);
                MessageLines.Send(Words("LW_Taken_FreeNoHome", r, r.townName, by).Resolve(), new GlobalTargetInfo(r.tile), MessageTypeDefOf.PositiveEvent);
                return;
            }
            if (!BringHome(r.pawn, captors, home)) return;
            End(comp, r);
            Record(comp, LWChronicleDefOf.LW_ColonistFreed, r, captors, LivingWorldComponent.WorldObjectById(r.townId) as Settlement);
            MessageLines.Send(Words(key, r, r.townName, by).Resolve(), r.pawn, MessageTypeDefOf.PositiveEvent);
        }

        /// <summary>Asked before the game decides whether a town under attack is defeated: when its last defenders have fallen, whoever it held stands free among the
        /// colony's people there. A retreat before that changes nothing.</summary>
        internal static void Notify_DefendersFell(Settlement town)
        {
            if (LivingWorldComponent.Instance is not { lw_taken: { } records } comp || !Hostages.EntryAllowed || town.Map is not { } map) return;
            List<TakenRecord> here = records.FindAll(r => r.townId == town.ID && Holder(comp, r) == town);
            if (here.Count == 0 || !SettlementDefeatUtility.IsDefeated(map, town.Faction)) return;
            foreach (TakenRecord r in here)
            {
                IntVec3 near = map.mapPawns.FreeColonistsSpawned.FirstOrDefault(c => !c.Downed)?.Position ?? map.Center;
                if (!BringBack(r.pawn, town.Faction, () => GenSpawn.Spawn(r.pawn, CellFinder.RandomClosewalkCellNear(near, map, 8), map))) continue;
                r.found = true;
                foreach (ChoiceLetter_TakenRansom letter in LettersOf(r)) Find.LetterStack.RemoveLetter(letter);
                Record(comp, LWChronicleDefOf.LW_ColonistFreed, r, town.Faction, town);
                Tell("LW_Taken_Found", r, town, r.pawn, MessageTypeDefOf.PositiveEvent);
            }
        }

        /// <summary>On the map of the town that held them, and the colony has not settled there: that is home.</summary>
        private static bool StillThere(TakenRecord r) => r.pawn is { Dead: false, Destroyed: false, MapHeld: { } map } && map.Tile == r.tile && map.ParentFaction != Faction.OfPlayer;

        // ---- The ransom and the way home ----

        /// <summary>Who is being set free right now: the game's list lets go of them, and the record is not touched before they stand somewhere.</summary>
        private static Pawn freeing;
        /// <summary>Tests: there is no way into the colony.</summary>
        internal static bool TestNoWay;

        /// <summary>The captive this letter is about while the ransom can be paid; null when it is moot.</summary>
        internal static TakenRecord Asked(Pawn captive, int since, bool accepting = false)
        {
            if (!Hostages.EntryAllowed || Of(captive) is not { told: not TakenTold.Nothing, freed: false } r || r.sinceTick != since) return null;
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (!Captive(comp, r)) return null;
            Faction captors = comp.FactionById(r.factionId);
            Settlement town = TownOf(comp, r);
            if (Sickness.Shut(town?.GetComponent<CompSettlementLife>())) return null;
            if (captors.HostileTo(Faction.OfPlayer)) return town != null ? r : null;
            if (accepting) Free(comp, r, captors, "LW_Taken_FreedPeace", captors);
            return null;
        }

        /// <summary>The colony's homes that people of the world can walk to. A gravship makes a home of the enemy town it landed on: not that one.</summary>
        private static IEnumerable<Map> Homes => Find.Maps.Where(m => Neighbourhood.OnSurface(m) && (m.ParentFaction is null or { IsPlayer: true } || m.Parent is DestroyedSettlement));

        /// <summary>Where a captive comes home to: the first home with the silver, and for nothing the first where somebody lives, or any. Null when there is none.</summary>
        internal static Map HomeFor(int price) => price > 0
            ? Homes.FirstOrDefault(m => Demands.ColonySilver(m) >= price)
            : Homes.FirstOrDefault(m => m.mapPawns.FreeColonistsSpawnedCount > 0) ?? Homes.FirstOrDefault();

        /// <summary>Why the ransom cannot be paid now; null when it can.</summary>
        internal static string WhyNot(TakenRecord r) => HomeFor(r.price) != null ? null
            : (HomeFor(0) == null ? "LW_Taken_NoHome" : "LW_Taken_NoSilver").Translate(r.pawn.Named("PAWN"), r.price.Named("AMOUNT")).Resolve();

        /// <summary>After the captive comes home, only the silver collected goes to the captors. No goodwill, for either side.</summary>
        internal static OfferResult TryPay(Pawn captive, int since)
        {
            if (Asked(captive, since, accepting: true) is not { } r) return OfferResult.Moot;
            if (HomeFor(r.price) is not { } home)
            {
                MessageLines.Send(WhyNot(r), MessageTypeDefOf.RejectInput, historical: false);
                return OfferResult.Retry;
            }
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Settlement town = TownOf(comp, r);
            Faction people = town.Faction;
            if (!BringHome(captive, people, home))
            {
                MessageLines.Send(Words("LW_Taken_NoWay", r, town).Resolve(), MessageTypeDefOf.RejectInput, historical: false);
                return OfferResult.Retry;
            }
            End(comp, r);
            int paid = 0;
            try { Demands.TakeColonySilverCounted(home, r.price, out paid); }
            catch (Exception e) { LWLog.ErrorOnce($"collecting the ransom for pawn {captive.thingIDNumber}: {e}", Gen.HashCombineInt(0x4c570f09, captive.thingIDNumber)); }
            if (paid > 0 && comp.StateFor(people) is { } fs) fs.treasury += paid;
            r.price = paid; // the closed record now supplies the amount for both accounts
            Record(comp, paid > 0 ? LWChronicleDefOf.LW_ColonistRansomed : LWChronicleDefOf.LW_ColonistFreed, r, people, town);
            Tell(paid > 0 ? "LW_Taken_Home" : "LW_Taken_Returned", r, town, captive, MessageTypeDefOf.PositiveEvent);
            return OfferResult.Done;
        }

        /// <summary>As the game brings home whom its own letter frees: off the list, out of the world, and into the colony. When that fails they are the captors' as before.</summary>
        private static bool BringHome(Pawn p, Faction people, Map map) => BringBack(p, people, () => Place(p, people, map));

        private static bool BringBack(Pawn p, Faction people, Action place)
        {
            freeing = p;
            try
            {
                people.kidnapped.RemoveKidnappedPawn(p);
                if (people.kidnapped.KidnappedPawnsListForReading.Contains(p)) return false;
                Find.WorldPawns.RemovePawn(p);
                place();
            }
            catch (Exception e) { LWLog.ErrorOnce($"pawn {p.thingIDNumber} could not be brought home: {e}", Gen.HashCombineInt(0x4c570f08, p.thingIDNumber)); }
            finally { freeing = null; }
            if (p.SpawnedOrAnyParentSpawned) return true;
            // On the list first: a colonist whom nobody holds gets a random people from the game on the way into the world.
            List<Pawn> captives = people.kidnapped.KidnappedPawnsListForReading;
            if (!captives.Contains(p)) captives.Add(p);
            if (!Find.WorldPawns.Contains(p)) Find.WorldPawns.PassToWorld(p);
            return false;
        }

        private static void Place(Pawn p, Faction people, Map map)
        {
            if (TestNoWay) return;
            if (people.def.techLevel >= TechLevel.Industrial)
            {
                IntVec3 spot = DropCellFinder.TradeDropSpot(map);
                if (!spot.InBounds(map)) return;
                var pod = new ActiveTransporterInfo();
                try
                {
                    if (pod.innerContainer.TryAdd(p)) DropPodUtility.MakeDropPodAt(spot, map, pod);
                }
                finally
                {
                    if (!p.SpawnedOrAnyParentSpawned && p.holdingOwner == pod.innerContainer) pod.innerContainer.Remove(p);
                }
                return;
            }
            bool Edge(Predicate<IntVec3> fits, out IntVec3 found) => CellFinder.TryFindRandomEdgeCellWith(c => c.Standable(map) && fits(c), map, CellFinder.EdgeRoadChance_Friendly, out found);
            IntVec3 cell = IntVec3.Invalid;
            // Who cannot walk, a baby too, is laid down near the colony and not at the edge of the map.
            if (p.Downed || !Edge(c => map.reachability.CanReachColony(c), out cell) && !Edge(_ => true, out cell)) cell = DropCellFinder.TradeDropSpot(map);
            if (cell.InBounds(map)) GenSpawn.Spawn(p, cell, map);
        }

        /// <summary>The button of the open matter.</summary>
        private static void OfferToPay(Pawn captive, int since)
        {
            if (Asked(captive, since) is { } r && WhyNot(r) == null)
                Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation(Words("LW_Taken_PayConfirm", r, TownOf(LivingWorldComponent.Instance, r)), () => Pay(captive, since)));
            else Pay(captive, since); // says why not
        }

        private static void Pay(Pawn captive, int since)
        {
            if (TryPay(captive, since) == OfferResult.Moot) MessageLines.Send("LW_Audit_Moot".Translate(), MessageTypeDefOf.RejectInput, historical: false);
        }

        // ---- The game's dice ----

        private static bool CanRestore(Pawn p) => p is { Dead: false, Destroyed: false, Spawned: false, holdingOwner: null }
            && Find.WorldPawns.Contains(p);

        /// <summary>Takes those with a record out of the captors' list for the length of the roll. Null when there are none.</summary>
        internal static List<TakenRecord> KeepOffRoll(KidnappedPawnsTracker captors)
        {
            if (LivingWorldComponent.Instance is not { lw_taken: { } records } comp || !DaysCount) return null;
            List<Pawn> captives = captors.KidnappedPawnsListForReading;
            List<TakenRecord> kept = records.FindAll(r => comp.FactionById(r.factionId)?.kidnapped == captors && captives.Contains(r.pawn)
                && CanRestore(r.pawn) && !Find.FactionManager.AllFactionsListForReading.Exists(f =>
                    f.kidnapped != captors && f.kidnapped.KidnappedPawnsListForReading.Contains(r.pawn)));
            if (kept.Count == 0) return null;
            captives.RemoveAll(p => kept.Exists(r => r.pawn == p));
            return kept;
        }

        /// <summary>Not who came home or died meanwhile: other mods can act during the roll.</summary>
        internal static void PutBack(KidnappedPawnsTracker captors, List<TakenRecord> kept)
        {
            foreach (TakenRecord r in kept)
            {
                Pawn p = r.pawn;
                if (Of(p) != r || LivingWorldComponent.Instance.FactionById(r.factionId)?.kidnapped != captors) continue;
                if (CanRestore(p) && !PawnUtility.IsKidnappedPawn(p))
                    captors.KidnappedPawnsListForReading.Add(p);
            }
        }

        // ---- What is shown ----

        internal static IEnumerable<Matter> Matters(int now)
        {
            foreach ((TakenRecord r, Settlement town) in Held())
            {
                var m = new Matter
                {
                    kind = MatterKind.Taken, sortId = r.pawn.thingIDNumber, target = new GlobalTargetInfo(town),
                    what = "LW_Taken_Matter".Translate(r.pawn.LabelShort, town.Label, Camps.DateOf(r.sinceTick)).Resolve(),
                };
                if (Sickness.Shut(town.GetComponent<CompSettlementLife>()))
                    m.due = "LW_Sick_Inspect".Translate().Resolve();
                else if (r.told == TakenTold.Nothing)
                {
                    m.dueTick = r.sinceTick + AskDays * GenDate.TicksPerDay;
                    m.due = (r.noHomeSince < 0 ? "LW_Taken_MatterWait" : "LW_Taken_MatterWaitNoHome").Translate(town.Label).Resolve();
                }
                else
                {
                    (Pawn captive, int since) = (r.pawn, r.sinceTick);
                    m.dueTick = r.EndAt(now);
                    m.due = (r.noHomeSince < 0 ? "LW_Taken_MatterPrice" : "LW_Taken_MatterPriceNoHome").Translate(r.price, OpenMatters.Left(m.dueTick - now)).Resolve();
                    m.urgent = m.dueTick - now < GenDate.TicksPerDay;
                    m.actLabel = "LW_Taken_MatterPay".Translate().Resolve();
                    m.act = () => OfferToPay(captive, since);
                }
                yield return m;
            }
            foreach (TakenRecord r in Freed())
                yield return new Matter
                {
                    kind = MatterKind.Taken, sortId = r.pawn.thingIDNumber, target = new GlobalTargetInfo(r.tile),
                    what = "LW_Taken_MatterFree".Translate(r.pawn.LabelShort).Resolve(),
                };
        }

        /// <summary>Changes when a captive comes, goes, is moved or is asked for: the page then builds its matters again.</summary>
        internal static int Stamp()
        {
            int stamp = 0;
            foreach ((TakenRecord r, _) in Held()) stamp = Gen.HashCombineInt(Gen.HashCombineInt(stamp, r.pawn.thingIDNumber), Gen.HashCombineInt(r.townId, r.noHomeSince < 0 ? (int)r.told : ~(int)r.told));
            foreach (TakenRecord r in Freed()) stamp = Gen.HashCombineInt(stamp, ~r.pawn.thingIDNumber);
            return stamp;
        }

        /// <summary>Who of the colony is held in this town; null for nobody.</summary>
        internal static string TownLine(CompSettlementLife town)
        {
            if (LivingWorldComponent.Instance?.lw_taken == null) return null;
            List<string> names = Held().Where(h => h.town == town.parent).Select(h => h.record.pawn.LabelShort).ToList();
            return names.Count == 0 ? null : "LW_Taken_Town".Translate(names.ToCommaList(useAnd: true)).Resolve();
        }

        /// <summary>The save goes on without the mod: they are on the game's own list, and only the record goes.</summary>
        internal static void Notify_PreparedForRemoval(LivingWorldComponent comp)
        {
            if (comp != null) comp.lw_taken = null;
        }
    }

    /// <summary>The town names its price. The letter can be put away: the open matter keeps the offer.</summary>
    public class ChoiceLetter_TakenRansom : ChoiceLetter
    {
        public Pawn captive;
        /// <summary>The tick they were taken, which tells this captivity from an earlier one.</summary>
        public int since = -1;

        // ChoiceLetter copies Text into the dialogue before it asks for Choices.
        public override void OpenLetter()
        {
            if (!ArchivedOnly && Taken.Of(captive) is { } r && r.sinceTick == since
                && Taken.Holder(LivingWorldComponent.Instance, r) is { } town)
                Text = Taken.OfferText(r, town);
            base.OpenLetter();
        }

        public override IEnumerable<DiaOption> Choices
        {
            get
            {
                if (ArchivedOnly || Taken.Asked(captive, since) is not { } r)
                {
                    yield return Option_Close;
                    yield break;
                }
                var pay = new DiaOption("LW_Taken_Pay".Translate(r.price))
                {
                    action = () =>
                    {
                        if (!ArchivedOnly) VisitorPleas.Resolve(this, Taken.TryPay(captive, since));
                    },
                    resolveTree = true,
                };
                if (Taken.WhyNot(r) is { } why) pay.Disable(why);
                yield return pay;
                yield return new DiaOption("LW_Taken_Later".Translate()) { action = () => Find.LetterStack.RemoveLetter(this), resolveTree = true };
            }
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_References.Look(ref captive, "captive");
            Scribe_Values.Look(ref since, "since", -1);
        }
    }

    /// <summary>If the game picked someone whose return the town handles, draw again among the remaining captives without a demand.</summary>
    [HarmonyPatch(typeof(IncidentWorker_RansomDemand), "RandomKidnappedColonist")]
    internal static class Patch_RansomDemand_Freed
    {
        public static void Postfix(ref Pawn __result)
        {
            if (!Taken.HandlesRansom(__result)) return;
            var offered = Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_RansomDemand>().Select(l => l.kidnapped).ToHashSet();
            __result = Find.FactionManager.AllFactionsListForReading.SelectMany(f => f.kidnapped.KidnappedPawnsListForReading)
                .Where(p => p.Faction == Faction.OfPlayer && p.RaceProps.Humanlike && !Taken.HandlesRansom(p) && !offered.Contains(p))
                .RandomElementWithFallback();
        }
    }

    /// <summary>The player may already have the demand open when it is withdrawn.</summary>
    [HarmonyPatch(typeof(ChoiceLetter_RansomDemand), nameof(ChoiceLetter_RansomDemand.Choices), MethodType.Getter)]
    internal static class Patch_RansomDemand_Choices
    {
        public static void Postfix(ChoiceLetter_RansomDemand __instance, ref IEnumerable<DiaOption> __result)
        {
            if (__instance.ArchivedOnly) return;
            var options = __result.ToList();
            if (options.FirstOrDefault()?.action is { } accept)
                options[0].action = () => { if (!__instance.ArchivedOnly && !Taken.HandlesRansom(__instance.kidnapped)) accept(); };
            __result = options;
        }
    }

    /// <summary>The game rolls in silence whether a captive joins the captors. Those with a record have a day of their own for that.</summary>
    [HarmonyPatch(typeof(KidnappedPawnsTracker), nameof(KidnappedPawnsTracker.KidnappedPawnsTrackerTick))]
    public static class Patch_KidnappedPawnsTracker_KidnappedPawnsTrackerTick_Taken
    {
        public static void Prefix(KidnappedPawnsTracker __instance, out List<TakenRecord> __state)
        {
            __state = null;
            if (HookGuard.Asked(typeof(Patch_KidnappedPawnsTracker_KidnappedPawnsTrackerTick_Taken)) || Find.TickManager.TicksGame % Taken.RollInterval != 0) return;
            try { if (HookGuard.CaptiveRoll.HasFinalizer) __state = Taken.KeepOffRoll(__instance); }
            catch (Exception e) { LWLog.ErrorOnce("captives kept off the roll: " + e, 0x4c570f05); }
        }

        /// <summary>Also when the roll threw: nobody may be missing from the list after it.</summary>
        public static void Finalizer(KidnappedPawnsTracker __instance, List<TakenRecord> __state)
        {
            HookGuard.RollFinished();
            if (__state != null) Taken.PutBack(__instance, __state);
        }
    }

    [HarmonyPatch(typeof(KidnappedPawnsTracker), nameof(KidnappedPawnsTracker.Kidnap))]
    public static class Patch_KidnappedPawnsTracker_Kidnap_Taken
    {
        public static void Prefix(Pawn pawn, Pawn kidnapper, Faction ___faction, out IncidentContext __state)
        {
            __state = null;
            try { __state = Taken.RaidOf(pawn, kidnapper, ___faction); }
            catch (Exception e) { LWLog.ErrorOnce("colonist carried off: " + e, 0x4c570f02); }
        }

        public static void Postfix(Pawn pawn, Faction ___faction, IncidentContext __state)
        {
            try { Taken.Notify_Kidnapped(pawn, ___faction, __state); }
            catch (Exception e) { LWLog.ErrorOnce("colonist held: " + e, 0x4c570f03); }
        }
    }

    [HarmonyPatch(typeof(KidnappedPawnsTracker), nameof(KidnappedPawnsTracker.RemoveKidnappedPawn))]
    public static class Patch_KidnappedPawnsTracker_RemoveKidnappedPawn_Taken
    {
        public static void Prefix(KidnappedPawnsTracker __instance, Pawn pawn, out bool __state) =>
            __state = __instance.KidnappedPawnsListForReading.Contains(pawn);

        public static void Postfix(KidnappedPawnsTracker __instance, Pawn pawn, bool __state)
        {
            if (!__state) return;
            try { Taken.Notify_Released(__instance, pawn); }
            catch (Exception e) { LWLog.ErrorOnce("colonist released: " + e, 0x4c570f04); }
        }
    }
}
