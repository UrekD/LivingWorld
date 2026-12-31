using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI.Group;

namespace LivingWorld
{
    /// <summary>What is going on at a group's home town, as its people carry it onto the colony map.</summary>
    // IncidentContext saves the byte. Older visits recorded a faction-wide war as 3.
    public enum HomeStory : byte { None, Sacked, Starving, PeopleAtWar, Fair, Thriving, KinReleased, KinExecuted, ColonyRaided, Hooked, War, ColonyHelped, KinCastOut, Sick, SilentNeighbour }

    /// <summary>
    /// Groups that walk in from a real town bring its story with them, without touching their AI: a mood thought for
    /// what is happening at home (sacked, raided or helped by the colony, starving, on drugs, at war, a fair, thriving), hunger when their town starves (guests
    /// then eat and buy food first), news they tell colonists they meet, and warm reunions of returning figures with
    /// colonists who know them.
    /// </summary>
    public static class VisitorStories
    {
        private static readonly List<Pawn> colonists = new List<Pawn>();

        public static HomeStory StoryOf(LivingWorldComponent comp, Settlement home)
        {
            CompSettlementLife life = home?.GetComponent<CompSettlementLife>();
            if (life == null || !life.Active) return HomeStory.None;
            int now = SimClock.TicksAbs;
            // What the colony did with one of their own, in the last month: that is what they talk about.
            if (life.captiveNews != CaptiveNews.None && Find.TickManager.TicksGame - life.captiveNewsTick < GenDate.TicksPerDay * 30)
                return life.captiveNews switch
                {
                    CaptiveNews.Executed => HomeStory.KinExecuted,
                    CaptiveNews.CastOut => HomeStory.KinCastOut,
                    _ => VisibleStory(HomeStory.KinReleased),
                };
            // Sacked: plundered, captured or burned in the last fortnight; or raided by the colony (a town the colony holds as a tributary has made its peace with that),
            // or helped by it. Of the colony's own deeds the last one counts, and thanks wait while the town is in need.
            bool helped = false, silentNeighbour = false;
            bool tellOfNeighbours = TaintedFood.On && comp.chronicle.RecentSilent(now);
            for (int i = comp.chronicle.entries.Count - 1; i >= 0; i--)
            {
                ChronicleEntry e = comp.chronicle.entries[i];
                long age = (long)now - e.ticksAbs;
                if (age >= GenDate.TicksPerDay * 30 || age > GenDate.TicksPerDay * 15 && (silentNeighbour || !tellOfNeighbours)) break;
                if (tellOfNeighbours && !silentNeighbour && e.defName == "LW_TownSilent" && e.worldObjectId != home.ID
                    && e.tile.Valid && e.tile.Layer == home.Tile.Layer && Find.WorldGrid.ApproxDistanceInTiles(home.Tile, e.tile) <= 8f)
                    silentNeighbour = true;
                if (age > GenDate.TicksPerDay * 15) continue;
                if (e.worldObjectId != home.ID) continue;
                if (e.def == LWChronicleDefOf.LW_SettlementPlundered || e.def == LWChronicleDefOf.LW_SettlementCaptured
                    || e.def == LWChronicleDefOf.LW_SettlementReclaimed) return HomeStory.Sacked;
                if (e.def == LWChronicleDefOf.LW_ColonyRaidedTown && !helped && Tributaries.RecordFor(home.ID) == null) return HomeStory.ColonyRaided;
                helped |= CreditedAt(home.ID, home.Faction?.loadID ?? -1, e);
            }
            if (Sickness.Sick(life)) return HomeStory.Sick;
            if (life.famineDays > 0 || life.hunger > 0.2f) return HomeStory.Starving;
            if (DrugTrade.Epidemic(life)) return HomeStory.Hooked;
            if (helped) return VisibleStory(HomeStory.ColonyHelped);
            if (silentNeighbour) return HomeStory.SilentNeighbour;
            if (WarAtHome(life)) return HomeStory.War;
            if (life.FairOn) return HomeStory.Fair;
            if (life.prosperity > 0.7f) return HomeStory.Thriving;
            return comp.ExistingStateFor(home.Faction) is FactionState owner && comp.AtWar(owner) ? HomeStory.PeopleAtWar : HomeStory.None;
        }

        /// <summary>The war is at this very town: it was fought over in the last fortnight, or a hostile band marches on it or camps before it.</summary>
        internal static bool WarAtHome(CompSettlementLife life)
        {
            if (FactionState.Since(SimClock.Now, life.lastFightTicks) <= GenDate.TicksPerDay * 15) return true;
            Settlement town = life.Settlement;
            int now = Find.TickManager.TicksGame;
            foreach (WorldParty band in LivingWorldComponent.Instance?.PartiesFor(town.ID, now) ?? WorldParty.All)
                if (band.destinationId == town.ID && Sieges.StateOf(band, now) != SiegeState.None && band.Faction?.HostileTo(town.Faction) == true) return true;
            return false;
        }

        /// <summary>A group from a known town arrived on a player home map.</summary>
        public static void Notify_GroupArrived(Lord lord, IncidentContext ctx) => Notify_GroupArrived(lord, ctx, false);

        internal static void Notify_GroupArrived(Lord lord, IncidentContext ctx, bool thank)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp.preparedForRemoval || LivingWorldComponent.WorldObjectById(ctx.originId) is not Settlement home) return; // a prepared save gains no memory of the mod
            HomeStory story = StoryOf(comp, home);
            if (thank) Thank(comp, ctx, story);
            ctx.story = (byte)story;
            foreach (Pawn p in lord.ownedPawns) ApplyArrivalStory(p, ctx.story);
            DrugTrade.Notify_GroupArrived(lord, ctx);
            GreyHosts.Arriving(lord, ctx);
        }

        internal static void ApplyArrivalStory(Pawn pawn, byte story)
        {
            if (!pawn.RaceProps.Humanlike) return;
            ThoughtDef thought = (HomeStory)story switch
            {
                HomeStory.Sacked => LWThoughtDefOf.LW_Visitor_HomeSacked,
                HomeStory.Starving => LWThoughtDefOf.LW_Visitor_HomeStarving,
                HomeStory.War => LWThoughtDefOf.LW_Visitor_WarAtTown,
                HomeStory.Fair => LWThoughtDefOf.LW_Visitor_HomeFair,
                HomeStory.Thriving => LWThoughtDefOf.LW_Visitor_HomeThriving,
                HomeStory.KinReleased => LWThoughtDefOf.LW_Visitor_KinReleased,
                HomeStory.KinExecuted => LWThoughtDefOf.LW_Visitor_KinExecuted,
                HomeStory.ColonyRaided => LWThoughtDefOf.LW_Visitor_ColonyRaided,
                HomeStory.Hooked => LWThoughtDefOf.LW_Visitor_HomeHooked,
                HomeStory.Sick => LWThoughtDefOf.LW_Visitor_HomeSick,
                HomeStory.ColonyHelped => LWThoughtDefOf.LW_Visitor_ColonyHelped,
                HomeStory.KinCastOut => LWThoughtDefOf.LW_Visitor_KinCastOut,
                _ => null,
            };
            if (thought != null) pawn.needs?.mood?.thoughts.memories.TryGainMemory(thought);
            if (story == (byte)HomeStory.Starving && pawn.needs?.food != null)
                pawn.needs.food.CurLevelPercentage = Mathf.Min(pawn.needs.food.CurLevelPercentage, 0.25f);
        }

        /// <summary>Hourly: someone from each group tells a colonist nearby about home; old acquaintances greet each other.</summary>
        public static void HourlyTick(LivingWorldComponent comp)
        {
            foreach (IncidentContext ctx in comp.contexts)
            {
                if (ctx.Fights || ctx.lordId < 0) continue;
                Lord lord = FindLord(ctx.lordId);
                if (lord?.Map == null || !lord.Map.IsPlayerHome) continue;
                colonists.Clear();
                colonists.AddRange(lord.Map.mapPawns.FreeColonistsSpawned);
                if (colonists.Count == 0) continue;
                Reunions(comp, ctx, lord);
                VisitorPleas.TryPlea(comp, ctx, lord);
                if (ctx.newsTold < 3 && NewsInteraction(ctx) != null && Rand.Chance(0.5f)) TellNews(ctx, lord);
                if (!ctx.warnedOfFeud && (TestWarnAlways || Rand.Chance(0.25f))) WarnOfFeud(comp, ctx, lord);
            }
        }

        /// <summary>Tests: a visiting group warns of an open feud at the first chance.</summary>
        public static bool TestWarnAlways;
        public static int StatFeudWarnings;

        /// <summary>
        /// Friendly visitors who heard of a blood feud sworn against one of the colonists warn them (once per visit): who is
        /// sworn, and whether the avenger is already gathering a war band (their return raid is pending).
        /// </summary>
        private static void WarnOfFeud(LivingWorldComponent comp, IncidentContext ctx, Lord lord)
        {
            if (lord.faction == null || lord.faction.HostileTo(Faction.OfPlayer)) return;
            Figure avenger = null;
            foreach (Figure f in comp.figures)
                if (f.FeudOpen && f.Alive && f.factionId != lord.faction.loadID && f.nemesis.MapHeld == lord.Map) avenger = f;
            if (avenger == null) return;
            foreach (Pawn teller in lord.ownedPawns)
            {
                if (!teller.RaceProps.Humanlike || !teller.Spawned || teller.Downed || teller.interactions == null) continue;
                InteractionDef warning = LWInteractionDefOf.LW_VisitorFeudWarning;
                // The hunted colonist if nearby and free to listen (not asleep or busy), else whoever is.
                Pawn listener = avenger.nemesis.Spawned && avenger.nemesis.Position.InHorDistOf(teller.Position, 12f) && CanTalk(teller, avenger.nemesis, warning)
                    ? avenger.nemesis : NearestColonist(teller, 8f, warning);
                if (listener == null || !teller.interactions.TryInteractWith(listener, warning)) continue;
                ctx.warnedOfFeud = true;
                StatFeudWarnings++;
                bool coming = comp.revenge.Any(r => r.figureId == avenger.id);
                MessageLines.Send((coming ? "LW_FeudWarningComing" : "LW_FeudWarning").Translate(teller.Named("TELLER"), avenger.name.Named("AVENGER"), (avenger.homeName ?? "?").Named("HOME"),
                    avenger.nemesisName.Named("SLAYER")), new LookTargets(teller, avenger.nemesis), coming ? MessageTypeDefOf.ThreatSmall : MessageTypeDefOf.NeutralEvent);
                return;
            }
        }

        internal static Lord FindLord(int loadId)
        {
            foreach (Map m in Find.Maps)
                foreach (Lord l in m.lordManager.lords)
                    if (l.loadID == loadId) return l;
            return null;
        }

        // The player can turn recollections off while a group is still visiting.
        internal static HomeStory VisibleStory(HomeStory story) =>
            story == HomeStory.SilentNeighbour && !TaintedFood.On ? HomeStory.None :
            (story is HomeStory.ColonyHelped or HomeStory.KinReleased) && !LivingWorldMod.Settings.showVisitorRecalls ? HomeStory.None : story;

        internal static InteractionDef NewsInteraction(IncidentContext ctx)
        {
            HomeStory story = VisibleStory((HomeStory)ctx.story);
            HomeStory thanks = VisibleStory((HomeStory)ctx.lw_thanksStory);
            if (ctx.newsTold == 0 && thanks != HomeStory.None) story = thanks;
            else if (story is HomeStory.ColonyHelped or HomeStory.KinReleased) return InteractionDefOf.Chitchat;
            return story switch
            {
                HomeStory.Sacked => LWInteractionDefOf.LW_VisitorNewsSacked,
                HomeStory.Starving => LWInteractionDefOf.LW_VisitorNewsStarving,
                HomeStory.War or HomeStory.PeopleAtWar => LWInteractionDefOf.LW_VisitorNewsWar, // its lines speak of their people's war
                HomeStory.Fair => LWInteractionDefOf.LW_VisitorNewsFair,
                HomeStory.KinReleased => LWInteractionDefOf.LW_VisitorNewsKinReleased,
                HomeStory.ColonyHelped => LWInteractionDefOf.LW_VisitorNewsColonyHelped,
                HomeStory.KinExecuted => LWInteractionDefOf.LW_VisitorNewsKinExecuted,
                HomeStory.ColonyRaided => LWInteractionDefOf.LW_VisitorNewsColonyRaided,
                HomeStory.Hooked => LWInteractionDefOf.LW_VisitorNewsHooked,
                HomeStory.Sick => LWInteractionDefOf.LW_VisitorNewsSick,
                HomeStory.SilentNeighbour => LWInteractionDefOf.LW_VisitorNewsSilentNeighbour,
                HomeStory.KinCastOut => LWInteractionDefOf.LW_VisitorNewsKinCastOut,
                HomeStory.None => null,
                _ => LWInteractionDefOf.LW_VisitorNewsThriving,
            };
        }

        private static void TellNews(IncidentContext ctx, Lord lord)
        {
            InteractionDef def = NewsInteraction(ctx);
            if (def == null) return;
            foreach (Pawn teller in lord.ownedPawns)
            {
                if (!teller.RaceProps.Humanlike || !teller.Spawned || teller.Downed || teller.interactions == null) continue;
                Pawn listener = NearestColonist(teller, 8f, def);
                if (listener != null && teller.interactions.TryInteractWith(listener, def))
                {
                    ctx.newsTold++;
                    Acquaint(teller, listener);
                    return;
                }
            }
        }

        /// <summary>The colonist and this figure or ruler now know each other (from news told, a reunion, a trade).</summary>
        private static void Acquaint(Pawn visitor, Pawn colonist)
        {
            if (Figures.Of(visitor) is Figure f) Figures.Befriend(f, colonist);
            else if (visitor.Faction?.leader == visitor && LivingWorldComponent.Instance.StateFor(visitor.Faction) is FactionState fs && !fs.rulerFriends.Contains(colonist.thingIDNumber))
                fs.rulerFriends.Add(colonist.thingIDNumber);
        }

        /// <summary>Colonists this visitor has met before: a returning figure's friends, a ruler's acquaintances.</summary>
        private static bool Knows(Pawn visitor, Pawn colonist)
        {
            if (Figures.Of(visitor) is Figure f) return f.visits >= 2 && f.friends.Contains(colonist.thingIDNumber);
            return visitor.Faction?.leader == visitor && LivingWorldComponent.Instance.ExistingStateFor(visitor.Faction) is FactionState fs && fs.rulerFriends.Contains(colonist.thingIDNumber);
        }

        // ---- Thanks, said once -----------

        /// <summary>
        /// One of a peaceful group that has just arrived thanks the colony for its last good deed at their town: once for each
        /// deed, whoever comes first. The same accounts and the same 30 days as <see cref="ReturnMention"/>. False when there is nothing to thank for, or when
        /// the colony raided the town or another people took it after the deed.
        /// </summary>
        internal static bool Thank(LivingWorldComponent comp, IncidentContext ctx, HomeStory? story = null)
        {
            if (ctx.Fights || !LivingWorldMod.Settings.showVisitorRecalls || LivingWorldComponent.WorldObjectById(ctx.originId) is not Settlement home
                || home.GetComponent<CompSettlementLife>() is not { Active: true } life || FindLord(ctx.lordId) is not { } lord
                || (story ?? StoryOf(comp, home)) is HomeStory.ColonyRaided or HomeStory.KinExecuted or HomeStory.KinCastOut) return false; // no thanks to those who did that since
            int now = SimClock.TicksAbs;
            if (LatestCredit(comp, ctx, now, now) is not { } deed || deed.id <= life.lw_thankedDeed) return false;
            // The story above looks back 15 days only, and a freed prisoner hides a raid from it. A tributary has made its peace with a raid, as there.
            bool tributary = Tributaries.RecordFor(home.ID) != null;
            if (comp.chronicle.entries.Any(e => e.id > deed.id && e.worldObjectId == home.ID && (e.def == LWChronicleDefOf.LW_ColonyRaidedTown && !tributary
                || e.def == LWChronicleDefOf.LW_SettlementCaptured || e.def == LWChronicleDefOf.LW_SettlementReclaimed))) return false;
            // Slaves for sale are not from the town.
            Pawn teller = lord.ownedPawns.Find(p => p.RaceProps.Humanlike && p.Spawned && !p.Downed && p.Faction == lord.faction && p.kindDef != PawnKindDefOf.Slave);
            if (teller == null) return false;
            life.lw_thankedDeed = deed.id;
            ctx.lw_thanksStory = (byte)(deed.def == LWChronicleDefOf.LW_PrisonerReleased ? HomeStory.KinReleased : HomeStory.ColonyHelped);
            CommodityDef good = deed.def == LWChronicleDefOf.LW_AidDelivered
                ? comp.aidRequests.FindLast(r => r.done && r.delivered >= r.wanted && r.settlementId == home.ID && r.id < deed.id)?.commodity : null;
            string key = deed.def == LWChronicleDefOf.LW_PatientHome ? "LW_Thanks_Patient"
                : deed.def == LWChronicleDefOf.LW_SicknessOver ? "LW_Thanks_Medicine" : deed.def == LWChronicleDefOf.LW_ColonyBrokeSiege ? "LW_Thanks_Siege"
                : deed.def == LWChronicleDefOf.LW_ColonySavedTown ? "LW_Thanks_Threat" : deed.def == LWChronicleDefOf.LW_WarDeadReturned ? "LW_Thanks_Dead"
                : deed.def == LWChronicleDefOf.LW_PrisonerReleased ? "LW_Thanks_Freed" : deed.def == LWRoadContractDefOf.LW_RoadContractDone ? "LW_Thanks_Road"
                : good != null ? "LW_Thanks_Goods" : "LW_Thanks_Help";
            MessageLines.Send(key.Translate(teller.LabelShort.Named("TELLER"), home.Label.Named("HOME"), (good?.label ?? "?").Named("GOOD")).Resolve(), teller, MessageTypeDefOf.PositiveEvent);
            return true;
        }

        // ---- A visitor recalls, on inspection only, a good deed credited to the colony at their town -----------

        /// <summary>
        /// The one line a visitor whose group is a registered visit (an exact vanilla or supported Hospitality visit lord,
        /// exactly one current context for its lord ID, one supported claim on its party) carries while it stands on the map:
        /// the dated account of a colony-credited good deed at its town, if such an account was entered into the chronicle no later than
        /// its group's arrival and no more than 30 days ago. Inspection only; the account is the saved chronicle text, never
        /// re-derived; a cached hit or miss per weak visitor pawn is rechecked against expiry, ownership and account presence.
        /// </summary>
        internal static string ReturnMention(LivingWorldComponent comp, Pawn visitor, int nowAbs)
        {
            if (comp == null || visitor == null || LivingWorldMod.PreparingForRemoval || comp.preparedForRemoval
                || !LivingWorldMod.Settings.showVisitorRecalls) return null; // display gate; recording is independent of it
            if (visitor.Dead || !visitor.Spawned || visitor.RaceProps?.Humanlike != true || visitor.Faction == null || visitor.Faction.IsPlayer) return null;
            Map map = visitor.Map;
            if (map == null || !map.IsPlayerHome) return null;
            Lord lord = visitor.GetLord();
            if (lord == null || lord.lordManager != map.lordManager || !map.lordManager.lords.Contains(lord)) return null;
            int lordSeen = 0;
            foreach (Lord l in map.lordManager.lords)
                if (l.loadID == lord.loadID && ++lordSeen > 1) return null; // a unique lord loadID
            if (!lord.ownedPawns.Contains(visitor)) return null;
            if (!SupportedVisitJob(lord.LordJob?.GetType())) return null; // collectors, traders, bodies and towns never arm

            IncidentContext ctx = null;
            foreach (IncidentContext c in comp.contexts)
            {
                if (c.lordId != lord.loadID) continue;
                if (ctx != null) return null; // exactly one current context for the lord ID (Bridge.ContextOf)
                ctx = c;
            }
            if (ctx == null || ctx.kind != ContextKind.Visit || ctx.id <= 0 || ctx.partyId < 0) return null;
            int idSeen = 0;
            foreach (IncidentContext c in comp.contexts)
                if (c.id == ctx.id && ++idSeen > 1) return null; // a positive unique context ID
            int ticksGame = Find.TickManager.TicksGame;
            if (ctx.createdTicks < 0 || ctx.createdTicks > ticksGame) return null;
            int arrivalAbs = nowAbs - (ticksGame - ctx.createdTicks); // G1: createdTicks are ticks-since-start

            Faction vf = visitor.Faction;
            if (vf != lord.faction || vf.defeated || !FactionState.IsSimulated(vf)) return null;
            if (ctx.factionId != vf.loadID) return null; // the context's faction is the visitor's own: a stale context after the town changed hands credits nothing
            if (LivingWorldComponent.WorldObjectById(ctx.originId) is not Settlement origin || !origin.Spawned || origin.Faction != vf) return null;
            if (comp.ExistingStateFor(vf) == null) return null; // the visitor's faction must be registered
            foreach (IncidentContext c in comp.contexts) // no other supported visit lord may claim the same party
            {
                if (c == ctx || c.kind != ContextKind.Visit || c.partyId != ctx.partyId) continue;
                Lord other = FindLord(c.lordId);
                if (other != null && SupportedVisitJob(other.LordJob?.GetType())) return null;
            }

            string visitorName = visitor.Name.ToString();
            string language = LanguageDatabase.activeLanguage?.folderName; // the language identifier, not the instance
            if (returnMentions.TryGetValue(visitor, out ReturnMentionEntry entry) && entry.comp == comp && entry.log == comp.chronicle
                && entry.revision == comp.chronicle.Revision && entry.arrivalAbs == arrivalAbs
                && entry.name == visitorName && entry.language == language) // a rename or a language switch must not serve stale text
            {
                if (entry.mention == null) return null; // a miss stays a miss until the log, the arrival, the name or the language moves
                ChronicleEntry e = comp.chronicle.Get(entry.entryId); // indexed lookup, not a log scan; the credited account must still be present...
                if (e != null && entry.entryId == e.id && nowAbs - e.ticksAbs >= 0 && nowAbs - e.ticksAbs < GenDate.TicksPerDay * 30)
                    return entry.mention; // ...and within the window
            }
            ChronicleEntry best = LatestCredit(comp, ctx, arrivalAbs, nowAbs);
            string mention = best == null || best.text.NullOrEmpty()
                ? null
                : "LW_Followup_ReturnMention".Translate(visitor.Named("VISITOR"), best.DateString.Named("DATE"), best.text.Named("ACCOUNT")).Resolve();
            ReturnMentionEntry fresh = new ReturnMentionEntry { comp = comp, log = comp.chronicle, revision = comp.chronicle.Revision, arrivalAbs = arrivalAbs, name = visitorName, language = language, entryId = best?.id ?? -1, mention = mention };
            returnMentions.Remove(visitor);
            returnMentions.Add(visitor, fresh);
            return mention;
        }

        /// <summary>An exact vanilla LordJob_VisitColony, or — when Hospitality is active — its exact Hospitality guest type.</summary>
        private static bool SupportedVisitJob(Type jobType)
        {
            if (jobType == null) return false;
            if (jobType == typeof(LordJob_VisitColony)) return true;
            return HospitalityCompat.Active && jobType == HospitalityCompat.VisitorWorkerType?.Assembly?.GetType("Hospitality.LordJob_VisitColony");
        }

        /// <summary>The most recent credited good deed at this group's origin, predating its registration and within 30 days.</summary>
        private static ChronicleEntry LatestCredit(LivingWorldComponent comp, IncidentContext ctx, int arrivalAbs, int nowAbs)
        {
            ChronicleEntry best = null;
            foreach (ChronicleEntry e in comp.chronicle.entries)
            {
                if (!CreditedAt(ctx.originId, ctx.factionId, e)) continue;
                if (e.ticksAbs > arrivalAbs || e.id >= ctx.id) continue; // predating the visit's registration, by date and by order
                int age = nowAbs - e.ticksAbs;
                if (age < 0 || age >= GenDate.TicksPerDay * 30) continue; // expired (or not yet entered)
                if (best == null || e.ticksAbs > best.ticksAbs || (e.ticksAbs == best.ticksAbs && e.id > best.id)) best = e;
            }
            return best;
        }

        /// <summary>A good deed of the colony at this town, for the people that holds it.</summary>
        private static bool CreditedAt(int townId, int peopleId, ChronicleEntry e)
        {
            if (e.factionA != Faction.OfPlayer.loadID || e.worldObjectId != townId) return false;
            if (e.def == LWChronicleDefOf.LW_ColonyBrokeSiege)
                return e.factionB != peopleId; // factionB is the attacker, who may hold the town by now
            return (e.def == LWChronicleDefOf.LW_PatientHome || e.def == LWChronicleDefOf.LW_WarDeadReturned || e.def == LWChronicleDefOf.LW_SicknessOver || e.def == LWChronicleDefOf.LW_AidDelivered
                || e.def == LWRoadContractDefOf.LW_RoadContractDone || e.def == LWChronicleDefOf.LW_PrisonerReleased
                || e.def == LWChronicleDefOf.LW_ColonySavedTown) && e.factionB == peopleId;
        }

        private sealed class ReturnMentionEntry
        {
            internal LivingWorldComponent comp;
            internal ChronicleLog log;
            internal int revision;
            internal int arrivalAbs;
            internal string name;
            internal string language;
            internal int entryId = -1;
            internal string mention;
        }

        // One hit or miss per weak visitor pawn, keyed by the pawn the mention names: a second pawn of the same lord is named
        // itself, not the first. The key dies with the pawn; a new visit moves arrivalAbs, so the entry recomputes.
        private static readonly ConditionalWeakTable<Pawn, ReturnMentionEntry> returnMentions = new ConditionalWeakTable<Pawn, ReturnMentionEntry>();

        /// <summary>A returning figure or ruler meets a colonist they have dealt with before: they greet each other.</summary>
        private static void Reunions(LivingWorldComponent comp, IncidentContext ctx, Lord lord)
        {
            if (ctx.reunited) return;
            foreach (Pawn visitor in lord.ownedPawns)
            {
                if (!visitor.Spawned || visitor.Downed || visitor.interactions == null) continue;
                if (Figures.Of(visitor) == null && visitor.Faction?.leader != visitor) continue;
                foreach (Pawn c in colonists)
                {
                    if (c.Downed || !Knows(visitor, c)) continue;
                    if (!c.Position.InHorDistOf(visitor.Position, 10f) || !CanTalk(visitor, c, LWInteractionDefOf.LW_Reunion) || !visitor.interactions.TryInteractWith(c, LWInteractionDefOf.LW_Reunion)) continue;
                    ctx.reunited = true;
                    MessageLines.Send("LW_Reunion".Translate(visitor.Named("VISITOR"), c.Named("COLONIST")), new LookTargets(visitor, c), MessageTypeDefOf.PositiveEvent);
                    return;
                }
            }
        }

        /// <summary>
        /// Vanilla would refuse (asleep, busy, mental state) or log an error (talked under 120 ticks ago) for this pair: ask
        /// first, as its own random interactions do.
        /// </summary>
        private static bool CanTalk(Pawn teller, Pawn listener, InteractionDef def) =>
            teller.interactions != null && (def.ignoreTimeSinceLastInteraction || !teller.interactions.InteractedTooRecentlyToInteract()) && teller.interactions.CanInteractNowWith(listener, def);

        private static Pawn NearestColonist(Pawn p, float range, InteractionDef def)
        {
            Pawn best = null;
            float bestD = range * range;
            foreach (Pawn c in colonists)
            {
                if (c.Downed || !c.Awake() || !CanTalk(p, c, def)) continue;
                float d = (c.Position - p.Position).LengthHorizontalSquared;
                if (d < bestD)
                {
                    bestD = d;
                    best = c;
                }
            }
            return best;
        }
    }

    [DefOf]
    public static class LWInteractionDefOf
    {
        public static InteractionDef LW_VisitorNewsSacked;
        public static InteractionDef LW_VisitorNewsStarving;
        public static InteractionDef LW_VisitorNewsWar;
        public static InteractionDef LW_VisitorNewsFair;
        public static InteractionDef LW_VisitorNewsThriving;
        public static InteractionDef LW_Reunion;
        public static InteractionDef LW_VisitorNewsKinReleased;
        public static InteractionDef LW_VisitorNewsKinExecuted;
        public static InteractionDef LW_VisitorNewsColonyRaided;
        public static InteractionDef LW_VisitorNewsHooked;
        public static InteractionDef LW_VisitorNewsSick;
        public static InteractionDef LW_VisitorNewsSilentNeighbour;
        public static InteractionDef LW_VisitorNewsColonyHelped;
        public static InteractionDef LW_VisitorNewsKinCastOut;
        public static InteractionDef LW_VisitorFeudWarning;

        static LWInteractionDefOf() => DefOfHelper.EnsureInitializedInCtor(typeof(LWInteractionDefOf));
    }
}
