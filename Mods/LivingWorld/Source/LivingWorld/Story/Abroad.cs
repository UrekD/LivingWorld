using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>The battle at a town while a call-home guard was there; saved by name, append only.</summary>
    public enum AbroadBattle : byte { None, Held, Fell }

    /// <summary>What a trip to a town would be; never saved.</summary>
    public enum AbroadKind : byte { None, Teach, Learn }

    /// <summary>What the colony may do at a town now: the trip kind or why none (<see cref="cannot"/>), the age gap and,
    /// for learning, the skill; read-only.</summary>
    public struct AbroadOffer
    {
        public AbroadKind kind;
        public string cannot;
        public int gap;
        public SkillDef skill;
    }

    /// <summary>A colonist walks to a friendly town with a colony party to teach or learn, or defends their home town when war comes;
    /// the party holds all the trip's state and exists exactly while the trip is on.</summary>
    public static class Abroad
    {
        public static int StatTrips, StatTaught, StatLearned, StatThreatsRooted, StatCalls, StatCallsTooFarMarch, StatCallsTooFarCamp, StatGuardBattles;
        /// <summary>Test hooks: the colony's tech level, the call home always in time, nobody to spare.</summary>
        internal static TechLevel? TestColonyTech;
        internal static bool TestAlwaysInTime, TestNoSpare;

        private const int CallSeed = 0x4c570bc0;

        private static int techTick = -1;
        private static TechLevel techCached;

        private static int Now => Find.TickManager.TicksGame;
        private static LivingWorldTuningDef T => Tuning.T;

        // ---- Switches ----------------------------------------------------------------------------------------------

        /// <summary>The component lives, the save is not prepared for removing the mod, and the world is played (not its
        /// history).</summary>
        internal static bool EntryAllowed
        {
            get
            {
                LivingWorldComponent comp = LivingWorldComponent.Instance;
                return comp?.CanAllocate == true && !comp.preparedForRemoval && !SimClock.InHistory;
            }
        }

        public static bool Active => LivingWorldMod.Settings.abroad && PlayerDiplomacy.Enabled && EntryAllowed;

        public static bool IsAbroadMission(EnvoyMission m) => m == EnvoyMission.PlayerTeach || m == EnvoyMission.PlayerLearn || m == EnvoyMission.PlayerHomeguard;

        public static bool Is(WorldParty p) => p != null && p.kind == LWPartyDefOf.LW_Envoy && p.Faction == Faction.OfPlayer && IsAbroadMission((EnvoyMission)p.mission);

        private static bool IsGuard(WorldParty p) => Is(p) && (EnvoyMission)p.mission == EnvoyMission.PlayerHomeguard;

        /// <summary>The living colonist the party carries (null: none).</summary>
        private static Pawn Guest(WorldParty p) => p.Passengers.FirstOrDefault(c => !c.Dead && c.Faction == Faction.OfPlayer);

        // ---- Tech --------------------------------------------------------------------------------------------------

        /// <summary>What the colony knows: its kind's level, or the highest (Neolithic and up) of which at least half the research
        /// projects are finished; computed once per tick.</summary>
        public static TechLevel ColonyTech()
        {
            if (TestColonyTech is TechLevel forced) return forced;
            int now = Now;
            if (techTick == now) return techCached;
            TechLevel best = Faction.OfPlayer?.def?.techLevel ?? TechLevel.Neolithic;
            var total = new Dictionary<TechLevel, int>();
            var done = new Dictionary<TechLevel, int>();
            foreach (ResearchProjectDef r in DefDatabase<ResearchProjectDef>.AllDefsListForReading)
            {
                total[r.techLevel] = total.TryGetValue(r.techLevel, out int t) ? t + 1 : 1;
                if (r.IsFinished) done[r.techLevel] = done.TryGetValue(r.techLevel, out int d) ? d + 1 : 1;
            }
            foreach (KeyValuePair<TechLevel, int> kv in total)
                if (kv.Key >= TechLevel.Neolithic && kv.Key > best && done.TryGetValue(kv.Key, out int finished) && finished * 2 >= kv.Value) best = kv.Key;
            techTick = now;
            techCached = best;
            return best;
        }

        private static TechLevel NextAge(Faction f) => (TechLevel)Mathf.Min((int)KnowHow.Effective(f) + 1, (int)TechLevel.Ultra);

        // ---- Who can go, and where ---------------------------------------------------------------------------------

        /// <summary>Whoever can travel for days (<see cref="Mercenaries.CanTravel"/>) or fight (<see cref="Mercenaries.CanGo"/>):
        /// a free grown colonist, neither pregnant nor ill, on a home of the colony.</summary>
        public static bool CanSend(Pawn p, bool fight) => SendBlocker(p, fight) == null;

        private static string SendBlocker(Pawn p, bool fight)
        {
            if (Mercenaries.TravelBlocker(p, fight) is string reason) return reason;
            if (!p.IsFreeNonSlaveColonist || !p.DevelopmentalStage.Adult()) return "LW_Travel_Adult";
            if (!fight && PregnancyUtility.GetPregnancyHediff(p) != null) return "LW_Travel_Pregnant";
            foreach (Hediff h in p.health.hediffSet.hediffs)
                if (h is HediffWithComps hc && hc.TryGetComp<HediffComp_Immunizable>() is HediffComp_Immunizable im && !im.FullyImmune) return "LW_Travel_Ill";
            return p.Map?.IsPlayerHome == true && p.Map.Parent is Settlement ? null : "LW_Travel_Away";
        }

        /// <summary>Someone grown stays behind on the map (as for a mercenary).</summary>
        public static bool Spare(Pawn p) => !TestNoSpare && p?.Map != null && p.Map.mapPawns.FreeAdultColonistsSpawned.Any(c => c != p);

        private static int Level(Pawn p, SkillDef def)
        {
            SkillRecord r = p.skills?.GetSkill(def);
            return r == null || r.TotallyDisabled ? 0 : r.Level;
        }

        /// <summary>The better of Intellectual and Crafting (0 when both are disabled).</summary>
        public static int TeachLevel(Pawn p) => Mathf.Max(Level(p, SkillDefOf.Intellectual), Level(p, SkillDefOf.Crafting));

        private static SkillDef TeachSkill(Pawn p) => Level(p, SkillDefOf.Intellectual) >= Level(p, SkillDefOf.Crafting) ? SkillDefOf.Intellectual : SkillDefOf.Crafting;

        /// <summary>The skill a colonist studies at the town: by what the town is known for.</summary>
        public static SkillDef LearnSkill(CompSettlementLife town)
        {
            switch (town?.specialty?.defName)
            {
                case "LW_Food":
                case "LW_Drugs":
                    return SkillDefOf.Plants;
                case "LW_Medicine":
                    return SkillDefOf.Medicine;
                case "LW_Textiles":
                case "LW_Components":
                case "LW_Weapons":
                case "LW_Apparel":
                    return SkillDefOf.Crafting;
                case "LW_Materials":
                    return SkillDefOf.Mining;
                case "LW_Luxuries":
                    return SkillDefOf.Artistic;
                case "LW_Animals":
                    return SkillDefOf.Animals;
                default:
                    return SkillDefOf.Intellectual;
            }
        }

        private static bool Reaches(Pawn p, Settlement town)
        {
            Map map = p.MapHeld;
            if (map == null || town == null || !map.Tile.Valid || !town.Tile.Valid) return false;
            PlanetLayer layer = map.Tile.Layer;
            return layer != null && layer.IsRootSurface && layer == town.Tile.Layer && Find.WorldReachability.CanReach(map.Tile, town.Tile);
        }

        private static int Days(int ticks) => Mathf.RoundToInt(ticks / (float)GenDate.TicksPerDay);

        private static int StayTicks(EnvoyMission m) =>
            (m == EnvoyMission.PlayerTeach ? T.abroadTeachDays : m == EnvoyMission.PlayerLearn ? T.abroadLearnDays : T.callHomeMaxDays) * GenDate.TicksPerDay;

        /// <summary>What a trip abroad does to the town's know-how at most: share of an age per level and per age of gap, capped.</summary>
        public static float TeachAmount(Pawn p, int gap) => Mathf.Min(T.abroadTeachMax, T.abroadTeachPerLevel * TeachLevel(p) * Mathf.Min(gap, 2));

        /// <summary>Experience of a stay of <paramref name="days"/> (a full stay adds the flat bonus), with the learning stats in;
        /// the skill itself applies its passion.</summary>
        public static float LearnXp(Pawn p, SkillDef skill, int gap, float days, bool full)
        {
            float xp = T.abroadLearnXpPerDay * days * (1f + 0.25f * (Mathf.Min(gap, 3) - 1)) + (full ? T.abroadLearnXpFlat : 0f);
            xp *= p.GetStatValue(StatDefOf.GlobalLearningFactor);
            if (skill == SkillDefOf.Animals) xp *= p.GetStatValue(StatDefOf.AnimalsLearningFactor);
            return xp;
        }

        /// <summary>What the skill keeps of it: with its passion, and no more than fits below the top of its last level (the game cuts the rest).</summary>
        private static float KeptXp(SkillRecord rec, float xp)
        {
            float top = Enumerable.Range(0, SkillRecord.MaxLevel + 1).Sum(i => SkillRecord.XpRequiredToLevelUpFrom(i)) - 1f;
            return Mathf.Clamp(xp * rec.LearnRateFactor(true), 0f, Mathf.Max(0f, top - rec.XpTotalEarned - rec.xpSinceLastLevel));
        }

        // ---- The offer ---------------------------------------------------------------------------------------------

        private static AbroadOffer Cannot(TaggedString why) => new AbroadOffer { cannot = why.Resolve() };

        /// <summary>The colony's trip to this town now, or why there is none; read-only.</summary>
        public static AbroadOffer Offer(Settlement town)
        {
            if (!EntryAllowed) return Cannot("LW_Abroad_Off".Translate());
            if (PartyBudget.PlayerBlocker() is string blocker) return Cannot(blocker);
            if (!Active) return Cannot("LW_Abroad_Off".Translate());
            Map home = Neighbourhood.Home;
            if (home == null || home.Parent is not Settlement) return Cannot("LW_Abroad_NoColony".Translate());
            CompSettlementLife life = town?.GetComponent<CompSettlementLife>();
            Faction f = town?.Faction;
            if (Sickness.Shut(life)) return Cannot("LW_Sick_Inspect".Translate());
            if (life == null || !life.Active || f == null || f.IsPlayer || f.defeated || !f.HasGoodwill || f.HostileTo(Faction.OfPlayer) || f.PlayerGoodwill < T.abroadMinGoodwill)
                return Cannot("LW_Abroad_Goodwill".Translate(f?.Name ?? "?", T.abroadMinGoodwill));
            if (!town.Tile.Valid || town.Tile.Layer != home.Tile.Layer || !Find.WorldReachability.CanReach(home.Tile, town.Tile)) return Cannot("LW_Abroad_NoRoute".Translate());
            if (TripTo(f) != null) return Cannot("LW_Abroad_Busy".Translate(f.Name));
            FactionState fs = LivingWorldComponent.Instance.ExistingStateFor(f);
            if (fs == null) return Cannot("LW_Abroad_Off".Translate());
            int gap = (int)ColonyTech() - (int)KnowHow.Effective(f);
            if (gap >= 1)
            {
                if (!KnowHow.Teachable(fs)) return Cannot("LW_Abroad_CannotLearn".Translate(f.Name));
                int wait = fs.lw_lastTaughtTick + T.abroadTeachCooldownDays * GenDate.TicksPerDay - Now;
                if (wait > 0) return Cannot("LW_Abroad_Cooldown".Translate(f.Name, wait.ToStringTicksToPeriod()));
                return new AbroadOffer { kind = AbroadKind.Teach, gap = gap };
            }
            if (gap <= -1) return new AbroadOffer { kind = AbroadKind.Learn, gap = -gap, skill = LearnSkill(life) };
            return Cannot("LW_Abroad_SameAge".Translate(f.Name));
        }

        /// <summary>The colony's teach or learn trip to this faction (on the way, there or back), if any: one at a time.</summary>
        private static WorldParty TripTo(Faction f)
        {
            foreach (WorldParty p in WorldParty.All)
                if (!p.Destroyed && Is(p) && p.targetFactionId == f.loadID && (EnvoyMission)p.mission != EnvoyMission.PlayerHomeguard) return p;
            return null;
        }

        // ---- Sending -----------------------------------------------------------------------------------------------

        private static string DepartureBlocker(Pawn p, bool fight) =>
            SendBlocker(p, fight) ?? (!Spare(p) ? "LW_Travel_Last" : null);

        /// <summary>The colonist sets out with a party of the colony (null and a message when they cannot).</summary>
        public static WorldParty Send(Pawn p, Settlement town, EnvoyMission m, WorldParty band = null, int threatId = -1)
        {
            if (!Active || !PartyBudget.CanLaunchPlayer(LWPartyDefOf.LW_Envoy) || p == null || town == null || !IsAbroadMission(m)) return null;
            bool guard = m == EnvoyMission.PlayerHomeguard;
            Map map = p.Map;
            Faction owner = town.Faction;
            string blocker = DepartureBlocker(p, guard);
            blocker ??= !town.Spawned || owner == null || owner.IsPlayer ? "LW_Travel_Town"
                : Sickness.Shut(town.GetComponent<CompSettlementLife>()) ? "LW_Sick_Inspect"
                : !Reaches(p, town) ? "LW_Abroad_NoRoute" : null;
            if (blocker != null)
            {
                MessageLines.Send(blocker.Translate(p.LabelShort), p, MessageTypeDefOf.RejectInput, historical: false);
                return null;
            }
            var colony = (Settlement)map.Parent;
            SkillDef skill = null;
            if (!guard)
            {
                // Two open confirmations cannot launch two trips: the offer is read again.
                AbroadOffer offer = Offer(town);
                if (offer.kind != (m == EnvoyMission.PlayerTeach ? AbroadKind.Teach : AbroadKind.Learn)
                    || (m == EnvoyMission.PlayerTeach && TeachLevel(p) < T.abroadTeachMinLevel)
                    || (m == EnvoyMission.PlayerLearn && (p.skills?.GetSkill(offer.skill)?.TotallyDisabled ?? true)))
                {
                    MessageLines.Send("LW_Travel_Offer".Translate(p.LabelShort), p, MessageTypeDefOf.RejectInput, historical: false);
                    return null;
                }
                skill = offer.skill;
            }
            if (!PartyBudget.CanLaunchPlayer(LWPartyDefOf.LW_Envoy)) return null;
            WorldParty party = WorldParty.Launch(LWPartyDefOf.LW_Envoy, Faction.OfPlayer, colony, town);
            party.targetFactionId = owner.loadID;
            party.mission = (byte)m;
            party.strength = 10f;
            party.lw_abroadSkill = skill;
            party.lw_abroadTown = town.Label;
            if (guard && band != null)
            {
                party.recordId = band.ID;
                party.secondFactionId = band.Faction?.loadID ?? -1;
            }
            if (guard) party.lw_threatId = threatId;
            if (!party.Board(p))
            {
                party.Disband();
                return null;
            }
            StatTrips++;
            MessageLines.Send("LW_Abroad_SetOut".Translate(p.Named("PAWN"), town.Label.Named("TOWN"), party.TicksToArrive().ToStringTicksToPeriod().Named("ETA")), new LookTargets(party), MessageTypeDefOf.NeutralEvent);
            return party;
        }

        // ---- The stay ----------------------------------------------------------------------------------------------

        /// <summary>The party stands at its goal tile (called every interval): it stays and never ends the trip (always false).</summary>
        internal static bool Arrived(WorldParty p)
        {
            try
            {
                Stay(p);
            }
            catch (Exception e)
            {
                LWLog.ErrorOnce("abroad stay: " + e, 0x4c570b10);
                if (!p.Destroyed && p.phase == PartyPhase.Outbound) p.TurnBack(); // TurnBack again would end the trip where it stands
            }
            return false;
        }

        /// <summary>The goal is gone (on the way, or after a load): a recorded battle has its outcome, a stay is cut short,
        /// else the trip turns back.</summary>
        internal static void DestinationLost(WorldParty p)
        {
            try
            {
                if (p.lw_abroadBattle != AbroadBattle.None) GuardOutcome(p);
                else if (p.lw_abroadSince >= 0) Stay(p);
                else
                {
                    Pawn guest = Guest(p);
                    // No route, or bandits on the road: the town itself may be well.
                    string key = ValidTown(p) == null ? "LW_Abroad_TurnedBack" : "LW_Abroad_WayBlocked";
                    if (guest != null) MessageLines.Send(key.Translate(guest.Named("PAWN"), TownLabel(p, guest).Named("TOWN")), new LookTargets(p), MessageTypeDefOf.NeutralEvent);
                    p.TurnBack();
                }
            }
            catch (Exception e)
            {
                LWLog.ErrorOnce("abroad destination lost: " + e, 0x4c570b11);
                if (!p.Destroyed && p.phase == PartyPhase.Outbound) p.TurnBack();
            }
        }

        private static string TownLabel(WorldParty p, Pawn guest) => p.Destination?.Label ?? p.lw_abroadTown
            ?? (guest != null && Roots.Of(guest) is { } root && root.settlementId == p.destinationId ? root.settlementName : null) ?? "?"; // a trip of an older save

        /// <summary>The town the party is at, if it still belongs to the trip's faction and the colony is on good terms with it.</summary>
        private static Settlement ValidTown(WorldParty p)
        {
            if (p.Destination is not Settlement town || !town.Spawned) return null;
            Faction owner = town.Faction;
            return owner == null || owner.IsPlayer || owner.HostileTo(Faction.OfPlayer) || owner.loadID != p.targetFactionId ? null : town;
        }

        private static void Stay(WorldParty p)
        {
            if (p.Destroyed) return;
            var m = (EnvoyMission)p.mission;
            Pawn guest = Guest(p);
            Settlement town = ValidTown(p);
            int now = Now;
            if (p.lw_abroadSince < 0)
            {
                // First arrival: the town may have changed while they walked.
                bool shut = Sickness.Shut(town?.GetComponent<CompSettlementLife>());
                if (town == null || guest == null || shut)
                {
                    if (guest != null) MessageLines.Send((shut ? "LW_Abroad_GatesShut" : "LW_Abroad_TurnedBack").Translate(guest.Named("PAWN"), TownLabel(p, guest).Named("TOWN")), new LookTargets(p), MessageTypeDefOf.NeutralEvent);
                    p.TurnBack();
                    return;
                }
                p.lw_abroadSince = now;
                p.lw_abroadUntil = now + StayTicks(m);
                if (m != EnvoyMission.PlayerHomeguard)
                    MessageLines.Send("LW_Abroad_Arrived".Translate(guest.Named("PAWN"), town.Label.Named("TOWN"), Days(StayTicks(m)).Named("DAYS")), new LookTargets(p), MessageTypeDefOf.NeutralEvent);
                return;
            }
            if (guest != null && Sickness.Shut(town?.GetComponent<CompSettlementLife>())) return;
            if (m == EnvoyMission.PlayerHomeguard)
            {
                GuardStep(p, guest, town, now);
                return;
            }
            if (town == null || guest == null)
            {
                CutShort(p, guest, now);
                return;
            }
            if (now < p.lw_abroadUntil) return;
            if (m == EnvoyMission.PlayerTeach) FinishTeach(p, guest, town);
            else FinishLearn(p, guest, town, StayTicks(m) / (float)GenDate.TicksPerDay, full: true);
            p.TurnBack();
        }

        /// <summary>The town shut its gates with colonists of ours inside: who cannot leave, and for how long (null: nobody is there).</summary>
        internal static string HeldAt(Settlement town, int days)
        {
            string text = null;
            foreach (WorldParty p in WorldParty.All)
            {
                if (p.Destroyed || p.phase != PartyPhase.Outbound || p.lw_abroadSince < 0 || p.Destination != town || !Is(p) || Guest(p) is not Pawn guest) continue;
                string line = "LW_Abroad_Held".Translate(guest.Named("PAWN"), town.Label.Named("TOWN"), CountLabel.Days(days).Named("DAYS")).Resolve();
                text = text == null ? line : text + " " + line;
            }
            return text;
        }

        /// <summary>The stay ends early (the town is gone or turned on the colony): a student keeps the days studied,
        /// a teacher taught nothing.</summary>
        private static void CutShort(WorldParty p, Pawn guest, int now)
        {
            if (guest != null)
            {
                var m = (EnvoyMission)p.mission;
                string label = TownLabel(p, guest);
                TaggedString text = "LW_Abroad_CutShort".Translate(guest.Named("PAWN"), label.Named("TOWN"));
                if (m == EnvoyMission.PlayerTeach) text += " " + "LW_Abroad_NothingTaught".Translate();
                MessageLines.Send(text, new LookTargets(p), MessageTypeDefOf.NeutralEvent);
                if (m == EnvoyMission.PlayerLearn)
                {
                    float days = Mathf.Min(now - p.lw_abroadSince, StayTicks(m)) / (float)GenDate.TicksPerDay;
                    if (days >= 1f) FinishLearn(p, guest, p.Destination as Settlement, days, full: false);
                }
            }
            p.TurnBack();
        }

        private static void FinishTeach(WorldParty p, Pawn guest, Settlement town)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Faction owner = town.Faction;
            FactionState fs = comp.StateFor(owner);
            int gap = (int)ColonyTech() - (int)KnowHow.Effective(owner);
            if (fs == null || gap < 1 || !KnowHow.Teachable(fs))
            {
                Find.LetterStack.ReceiveLetter("LW_Abroad_NothingLabel".Translate(), "LW_Abroad_NothingText".Translate(owner.NameColored.Named("FACTION"), guest.Named("PAWN")) + " " + WalkingHome(guest),
                    LetterDefOf.NeutralEvent, new LookTargets(p), owner);
                return;
            }
            TechLevel next = NextAge(owner);
            float added = KnowHow.Teach(comp, fs, TeachAmount(guest, gap));
            StatTaught++;
            owner.TryAffectGoodwillWith(Faction.OfPlayer, T.abroadTeachGoodwill, canSendMessage: false, canSendHostilityLetter: false, reason: LWHistoryDefOf.LW_TaughtOurPeople);
            CompSettlementLife life = town.GetComponent<CompSettlementLife>();
            if (life != null) life.fame = Mathf.Clamp(life.fame + T.abroadTeachFame, -1f, 1f);
            int days = Days(StayTicks(EnvoyMission.PlayerTeach));
            ChronicleEventDef def = LWChronicleDefOf.LW_ColonyTaught;
            comp.chronicle.Record(def, def.text.Formatted(guest.LabelShort.Named("PAWN"), Faction.OfPlayer.Name.Named("COLONY"), town.Label.Named("SETTLEMENT"), days.Named("DAYS"),
                owner.Name.Named("FACTION")).Resolve(), Faction.OfPlayer, owner, town, silent: true); // its own letter follows
            Legends.Add(guest, "LW_Deed_Taught".Translate(town.Label).Resolve());
            fs.lw_lastTaughtTick = Now;
            Find.LetterStack.ReceiveLetter("LW_Abroad_TaughtLabel".Translate(town.Label), "LW_Abroad_TaughtText".Translate(guest.Named("PAWN"), town.Label.Named("TOWN"), days.Named("DAYS"),
                owner.NameColored.Named("FACTION"), added.ToStringPercent().Named("AMOUNT"), next.ToStringHuman().Named("TECH")) + " " + WalkingHome(guest),
                LetterDefOf.PositiveEvent, new LookTargets(p), owner);
        }

        private static void FinishLearn(WorldParty p, Pawn guest, Settlement town, float days, bool full)
        {
            SkillDef skill = p.lw_abroadSkill ?? SkillDefOf.Intellectual;
            SkillRecord rec = guest.skills?.GetSkill(skill);
            if (rec == null || rec.TotallyDisabled) return;
            Faction owner = LivingWorldComponent.Instance.FactionById(p.targetFactionId);
            int gap = Mathf.Clamp(owner == null ? 1 : (int)KnowHow.Effective(owner) - (int)ColonyTech(), 1, 3);
            float xp = LearnXp(guest, skill, gap, days, full);
            float kept = KeptXp(rec, xp);
            rec.Learn(xp, direct: true);
            StatLearned++;
            string label = town?.Label ?? TownLabel(p, guest);
            Legends.Add(guest, "LW_Deed_Learned".Translate(label, skill.label).Resolve());
            Find.LetterStack.ReceiveLetter("LW_Abroad_LearnedLabel".Translate(label), "LW_Abroad_LearnedText".Translate(guest.Named("PAWN"), skill.label.Named("SKILL"), label.Named("TOWN"),
                Mathf.RoundToInt(days).Named("DAYS"), Mathf.RoundToInt(kept).Named("XP")) + " " + WalkingHome(guest),
                LetterDefOf.PositiveEvent, new LookTargets(p), owner);
        }

        /// <summary>The key starts with the pronoun and is translated on its own, so its first letter is capitalised here.</summary>
        private static TaggedString WalkingHome(Pawn p) => "LW_Abroad_WalkingHome".Translate(p.Named("PAWN")).CapitalizeFirst();

        // ---- Home --------------------------------------------------------------------------------------------------

        /// <summary>The party is back at the colony: they walk in from the map's edge, hungry and tired.</summary>
        internal static void Home(WorldParty p)
        {
            try
            {
                Map map = p.PlayerHome();
                if (map == null) return; // no map to walk into: removing the party makes a caravan of them
                List<Pawn> back = p.Disembark(map);
                var m = (EnvoyMission)p.mission;
                Settlement town = p.Destination as Settlement;
                FactionState fs = town?.Faction == null ? null : LivingWorldComponent.Instance.StateFor(town.Faction);
                bool taught = m == EnvoyMission.PlayerTeach && fs != null && p.lw_abroadSince >= 0 && fs.lw_lastTaughtTick >= p.lw_abroadSince;
                foreach (Pawn pawn in back)
                {
                    if (pawn.needs?.food != null) pawn.needs.food.CurLevelPercentage = Mathf.Min(pawn.needs.food.CurLevelPercentage, T.abroadBackNeedMax);
                    if (pawn.needs?.rest != null) pawn.needs.rest.CurLevelPercentage = Mathf.Min(pawn.needs.rest.CurLevelPercentage, T.abroadBackNeedMax);
                    MessageLines.Send("LW_Abroad_Back".Translate(pawn.Named("PAWN"), TownLabel(p, pawn).Named("TOWN")), pawn, MessageTypeDefOf.PositiveEvent);
                    if (taught && Roots.Of(pawn)?.settlementId == p.destinationId && pawn.needs?.mood != null)
                        pawn.needs.mood.thoughts.memories.TryGainMemory(LWThoughtDefOf.LW_HomeHelped);
                }
            }
            catch (Exception e)
            {
                LWLog.ErrorOnce("abroad home: " + e, 0x4c570b12);
                try
                {
                    Map map = p.PlayerHome();
                    if (map != null) p.Disembark(map);
                }
                catch (Exception e2)
                {
                    LWLog.ErrorOnce("abroad home disembark: " + e2, 0x4c570b13);
                }
            }
        }

        // ---- The call home: the trigger ----------------------------------------------------------------------------

        private static int Best(Pawn p) => Mathf.Max(Level(p, SkillDefOf.Shooting), Level(p, SkillDefOf.Melee));

        /// <summary>When the war band is camped before the town: how long until it storms; else how long until it arrives
        /// and then the window.</summary>
        internal static int StormIn(WorldParty band, CompSettlementLife town) =>
            Mathf.Max(band.Besieging ? band.siegeUntilTick - Now : band.TicksToArrive() + Sieges.WindowTicks(band, town), TownThreats.HeldUntil(town?.Settlement) - Now);

        /// <summary>How long until a town threat reaches the town. Whoever comes after that finds the fight begun without them.</summary>
        private static int StormIn(TownThreat threat) => threat.phase == TownThreatPhase.Warning ? threat.fightTick - Now : 0;

        private static bool InTimeFor(Pawn p, Settlement town, int stormIn, out int walk)
        {
            walk = CaravanEta.Ticks(Find.WorldGrid.ApproxDistanceInTiles(p.MapHeld.Tile, town.Tile));
            bool reach = !CaravanEta.TestUnreachable && Reaches(p, town);
            return reach && (TestAlwaysInTime || CaravanEta.InTime(walk, stormIn));
        }

        private static bool IsAbroad(Pawn p)
        {
            foreach (WorldParty party in WorldParty.All)
                if (Is(party) && party.Passengers.Contains(p)) return true;
            return false;
        }

        private static ChoiceLetter_CallHome OpenCallLetter(Pawn p)
        {
            foreach (Letter l in Find.LetterStack.LettersListForReading)
                if (l is ChoiceLetter_CallHome c && !c.answered && c.pawn == p) return c;
            return null;
        }

        /// <summary>The colonist who asks to defend the town: the best fighter of those who grew up there and can go (null: nobody).</summary>
        private static Pawn Caller(CompSettlementLife life)
        {
            Settlement town = life.Settlement;
            Faction owner = town.Faction;
            if (!life.Active || Sickness.Shut(life) || owner == null || owner.IsPlayer || owner.HostileTo(Faction.OfPlayer)) return null;
            bool rooted = false;
            Pawn best = null;
            foreach (PawnRoot r in LivingWorldComponent.Instance.roots)
            {
                Pawn p = r.pawn;
                if (r.settlementId != town.ID || p == null || p.Dead || p.Faction != Faction.OfPlayer) continue;
                rooted = true;
                if (!CanSend(p, true) || !Spare(p) || IsAbroad(p) || OpenCallLetter(p) != null) continue;
                if (best == null || Best(p) > Best(best) || (Best(p) == Best(best) && p.thingIDNumber < best.thingIDNumber)) best = p;
            }
            if (rooted) StatThreatsRooted++;
            return best;
        }

        /// <summary>A war band marches on or camps before a town of a faction on good terms with the colony: a colonist who grew
        /// up there may ask to defend it; no random numbers are drawn.</summary>
        internal static void Notify_Threat(WorldParty band, CompSettlementLife town)
        {
            if (!Active || band == null || town == null || band.Destroyed) return;
            try
            {
                Threat(band, town);
            }
            catch (Exception e)
            {
                LWLog.ErrorOnce("abroad call: " + e, 0x4c570b14);
            }
        }

        private static void Threat(WorldParty band, CompSettlementLife life)
        {
            if (band.kind != LWPartyDefOf.LW_WarBand || band.phase != PartyPhase.Outbound || band.lw_calledHome || band.Faction == null) return;
            Settlement town = life.Settlement;
            if (town.Faction == null || !band.Faction.HostileTo(town.Faction) || Caller(life) is not Pawn best) return;
            bool camped = band.Besieging;
            int stormIn = StormIn(band, life);
            if (!InTimeFor(best, town, stormIn, out int walk))
            {
                if (camped) StatCallsTooFarCamp++;
                else StatCallsTooFarMarch++;
                return;
            }
            ChoiceLetter_CallHome letter = Call(best, town, walk, stormIn, band.Faction, "LW_CallHome_Text", band.Faction.NameColored.Named("FACTION"),
                (camped ? "LW_CallHome_Camped" : "LW_CallHome_Marching").Translate().Named("STATE"));
            letter.bandId = band.ID;
            band.lw_calledHome = true;
            Find.LetterStack.ReceiveLetter(letter);
        }

        /// <summary>The first sign of animals, insects or mechanoids near a town of a faction on good terms with the colony: a colonist who grew up there may ask to defend it, if they
        /// can be there before the attack (specs/town-threats.md, section 3). The game's random numbers stay as they are.</summary>
        internal static void Notify_Threat(TownThreat threat, CompSettlementLife town)
        {
            if (!Active || threat is not { phase: TownThreatPhase.Warning } || town == null) return;
            Rand.PushState(Gen.HashCombineInt(CallSeed, threat.id));
            try
            {
                Settlement s = town.Settlement;
                if (Caller(town) is not Pawn best) return;
                int stormIn = StormIn(threat);
                if (!InTimeFor(best, s, stormIn, out int walk))
                {
                    StatCallsTooFarMarch++;
                    return;
                }
                ChoiceLetter_CallHome letter = Call(best, s, walk, stormIn, s.Faction, "LW_CallHome_ThreatText", ThreatNews.Attackers(threat).CapitalizeFirst().Named("ATTACKERS"));
                letter.lw_threatId = threat.id;
                Find.LetterStack.ReceiveLetter(letter);
            }
            catch (Exception e)
            {
                LWLog.ErrorOnce("abroad call: " + e, 0x4c570b14);
            }
            finally
            {
                Rand.PopState();
            }
        }

        /// <summary>The letter in which they ask; whoever sends it says against what.</summary>
        private static ChoiceLetter_CallHome Call(Pawn best, Settlement town, int walk, int stormIn, Faction related, string text, params NamedArgument[] attack)
        {
            var letter = (ChoiceLetter_CallHome)LetterMaker.MakeLetter(LWLetterDefOf.LW_CallHome);
            letter.Label = "LW_CallHome_Label".Translate(best.Named("PAWN"));
            float partyWalk = Find.WorldGrid.ApproxDistanceInTiles(best.MapHeld.Tile, town.Tile) * LWPartyDefOf.LW_Envoy.ticksPerTile * 1.3f;
            letter.Text = text.Translate(attack.Concat(new[] { town.Label.Named("TOWN"), best.Named("PAWN"), Mathf.RoundToInt(partyWalk).ToStringTicksToPeriod().Named("WALK"),
                Mathf.Max(0, stormIn).ToStringTicksToPeriod().Named("STORM"), Mathf.Min(T.callHomeFactorCap, T.callHomeFactorPerLevel * Best(best)).ToStringPercent().Named("BONUS") }).ToArray());
            letter.lookTargets = new LookTargets(town);
            letter.relatedFaction = related;
            letter.pawn = best;
            letter.townId = town.ID;
            letter.townName = town.Label;
            letter.ownerId = town.Faction.loadID;
            int wait = stormIn - Mathf.CeilToInt(walk / Mathf.Max(0.01f, T.caravanEtaInTimeShare));
            letter.StartTimeout(Mathf.Clamp(wait, GenDate.TicksPerHour, GenDate.TicksPerDay));
            StatCalls++;
            return letter;
        }

        // ---- The call home: the letter -----------------------------------------------------------------------------

        private static WorldParty BandOf(ChoiceLetter_CallHome l)
        {
            foreach (WorldParty p in WorldParty.All)
                if (p.ID == l.bandId && !p.Destroyed && p.kind == LWPartyDefOf.LW_WarBand) return p;
            return null;
        }

        /// <summary>The town threat of this ID, while it is open at this town.</summary>
        private static TownThreat ThreatAt(int townId, int id) => TownThreats.Of(LivingWorldComponent.Instance, townId) is { } r && r.id == id ? r : null;

        /// <summary>The town changed hands or turned hostile, or the band is gone or marching elsewhere, or the town threat is over: nothing is left to
        /// defend.</summary>
        internal static bool Moot(ChoiceLetter_CallHome l)
        {
            if (LivingWorldComponent.WorldObjectById(l.townId) is not Settlement town || !town.Spawned) return true;
            Faction owner = town.Faction;
            if (owner == null || owner.IsPlayer || owner.HostileTo(Faction.OfPlayer) || owner.loadID != l.ownerId) return true;
            if (l.lw_threatId >= 0) return ThreatAt(l.townId, l.lw_threatId) == null;
            WorldParty band = BandOf(l);
            return band == null || band.phase != PartyPhase.Outbound || band.destinationId != l.townId;
        }

        /// <summary>Why the colonist cannot be let go now (null: they can).</summary>
        internal static string CannotGo(ChoiceLetter_CallHome l)
        {
            Pawn p = l.pawn;
            if (!EntryAllowed) return "LW_Abroad_Off".Translate().Resolve();
            if (PartyBudget.PlayerBlocker() is string blocker) return blocker;
            if (!Active) return "LW_Abroad_Off".Translate().Resolve();
            if (DepartureBlocker(p, true) is string key) return key.Translate(p?.LabelShort ?? "?").Resolve();
            if (Moot(l)) return "LW_CallHome_Safe".Translate(l.townName ?? "?").Resolve();
            var town = (Settlement)LivingWorldComponent.WorldObjectById(l.townId);
            CompSettlementLife life = town.GetComponent<CompSettlementLife>();
            if (Sickness.Shut(life)) return "LW_Sick_Inspect".Translate().Resolve();
            if (life == null || !InTimeFor(p, town, l.lw_threatId >= 0 ? StormIn(ThreatAt(l.townId, l.lw_threatId)) : StormIn(BandOf(l), life), out _)) return "LW_CallHome_TooLate".Translate(p.LabelShort).Resolve();
            return null;
        }

        /// <summary>Let them go (does nothing when they cannot).</summary>
        internal static void Go(ChoiceLetter_CallHome l)
        {
            if (l.answered) return;
            if (CannotGo(l) != null) return;
            l.answered = Send(l.pawn, (Settlement)LivingWorldComponent.WorldObjectById(l.townId), EnvoyMission.PlayerHomeguard, BandOf(l), l.lw_threatId) != null;
        }

        /// <summary>Keep them here, and what silence means (<paramref name="silent"/>: the letter timed out or was dismissed);
        /// they resent it only when they could have gone.</summary>
        internal static void Refuse(ChoiceLetter_CallHome l, bool silent)
        {
            if (l.answered) return;
            l.answered = true;
            Pawn p = l.pawn;
            if (p == null || p.Dead || p.Destroyed || p.Faction != Faction.OfPlayer || p.needs?.mood == null || CannotGo(l) != null) return;
            p.needs.mood.thoughts.memories.TryGainMemory(LWThoughtDefOf.LW_CallHomeRefused);
            if (silent) MessageLines.Send("LW_CallHome_Silence".Translate(p.Named("PAWN"), (l.townName ?? "?").Named("TOWN")), p, MessageTypeDefOf.NegativeEvent);
        }

        /// <summary>Letters whose colonist is gone or whose call is moot are removed silently; a timed-out letter is removed,
        /// which refuses it.</summary>
        internal static void HourlyTick(LivingWorldComponent comp)
        {
            foreach (Letter letter in Find.LetterStack.LettersListForReading.ToArray())
            {
                if (letter is not ChoiceLetter_CallHome l) continue;
                try
                {
                    if (l.answered || l.pawn == null || l.pawn.Dead || l.pawn.Destroyed || l.pawn.Discarded || Moot(l))
                    {
                        l.answered = true;
                        Find.LetterStack.RemoveLetter(l);
                    }
                    else if (l.TimeoutPassed) Find.LetterStack.RemoveLetter(l);
                }
                catch (System.Exception e)
                {
                    LWLog.ErrorOnce("abroad letters: " + e, 0x4c570b17);
                }
            }
        }

        // ---- The call home: while there ----------------------------------------------------------------------------

        private static bool Present(WorldParty p, int townId) =>
            IsGuard(p) && !p.Destroyed && p.phase == PartyPhase.Outbound && p.lw_abroadSince >= 0 && p.destinationId == townId && Guest(p) != null;

        /// <summary>The town's defence factor from the colonists who came home to defend it: exactly 1 with none there.</summary>
        public static float DefenceFactor(CompSettlementLife town)
        {
            if (town == null || SimClock.InHistory) return 1f;
            int id = town.Settlement.ID;
            float sum = 0f;
            bool any = false;
            List<WorldParty> all = WorldParty.All;
            for (int i = 0; i < all.Count; i++)
            {
                WorldParty p = all[i];
                if (!Present(p, id)) continue;
                any = true;
                sum += T.callHomeFactorPerLevel * Best(Guest(p));
            }
            return any ? 1f + Mathf.Min(T.callHomeFactorCap, sum) : 1f;
        }

        /// <summary>A battle at the town: its guards there are told how it went (each acts on it at the next step); nothing
        /// else is written and no number is drawn.</summary>
        internal static void Notify_Battle(int townId, bool attackerWon) => Notify_Battle(townId, attackerWon, null, null);

        /// <summary>The actual attacker and owner are kept only for the outcome text, never in the mission's saved fields.</summary>
        internal static void Notify_Battle(int townId, bool attackerWon, Faction attacker, Faction owner)
        {
            try
            {
                bool hit = false;
                List<WorldParty> all = WorldParty.All;
                for (int i = 0; i < all.Count; i++)
                    if (Present(all[i], townId))
                    {
                        WorldParty party = all[i];
                        party.lw_abroadBattle = attackerWon ? AbroadBattle.Fell : AbroadBattle.Held;
                        party.lw_battleAttacker = attacker;
                        party.lw_battleOwner = owner;
                        hit = true;
                    }
                if (hit) StatGuardBattles++;
            }
            catch (Exception e)
            {
                LWLog.ErrorOnce("abroad battle: " + e, 0x4c570b15);
            }
        }

        /// <summary>The fight of a town threat is decided: those who came home for it are told how it went, as after a battle. <paramref name="attackers"/> are kept only for the outcome text.</summary>
        internal static void Notify_ThreatEnded(TownThreat threat, bool won, string attackers)
        {
            try
            {
                bool hit = false;
                foreach (WorldParty p in WorldParty.All)
                {
                    if (p.lw_threatId != threat.id || !Present(p, threat.townId) || ValidTown(p) is not { } town) continue;
                    p.lw_abroadBattle = won ? AbroadBattle.Held : AbroadBattle.Fell;
                    p.lw_battleThreat = attackers;
                    p.lw_battleOwner = town.Faction;
                    hit = true;
                }
                if (hit) StatGuardBattles++;
            }
            catch (Exception e)
            {
                LWLog.ErrorOnce("abroad battle: " + e, 0x4c570b15);
            }
        }

        private static void GuardStep(WorldParty p, Pawn guest, Settlement validTown, int now)
        {
            // The battle first: the band has always left by now, and the town may be gone.
            if (p.lw_abroadBattle != AbroadBattle.None)
            {
                GuardOutcome(p);
                return;
            }
            if (p.lw_threatId >= 0)
            {
                ThreatStep(p, guest, validTown);
                return;
            }
            WorldParty band = null;
            foreach (WorldParty b in WorldParty.All)
                if (b.ID == p.recordId && !b.Destroyed && b.kind == LWPartyDefOf.LW_WarBand)
                {
                    band = b;
                    break;
                }
            string town = TownLabel(p, guest);
            if (guest == null)
            {
                p.TurnBack();
                return;
            }
            if (validTown == null || band == null || band.phase != PartyPhase.Outbound || band.destinationId != p.destinationId)
            {
                string key = validTown == null ? "LW_CallHome_TownInvalid" : "LW_CallHome_BandUnavailable";
                MessageLines.Send(key.Translate(guest.Named("PAWN"), town.Named("TOWN")), new LookTargets(p), MessageTypeDefOf.NeutralEvent);
                p.TurnBack();
                return;
            }
            if (now >= p.lw_abroadUntil)
            {
                MessageLines.Send("LW_CallHome_TimeUp".Translate(guest.Named("PAWN"), town.Named("TOWN")), new LookTargets(p), MessageTypeDefOf.NeutralEvent);
                p.TurnBack();
            }
        }

        /// <summary>They stay as long as the threat they came for is open, also while a caravan of the colony fights it on the town's map, unless it had begun before they came.</summary>
        private static void ThreatStep(WorldParty p, Pawn guest, Settlement validTown)
        {
            TownThreat threat = ThreatAt(p.destinationId, p.lw_threatId);
            string key = validTown == null ? "LW_CallHome_TownInvalid" : threat == null ? "LW_CallHome_ThreatGone"
                : threat.phase == TownThreatPhase.Fight && p.lw_abroadSince > threat.Begun ? "LW_CallHome_ThreatBegun" : null;
            if (guest != null && key == null) return;
            if (guest != null) MessageLines.Send(key.Translate(guest.Named("PAWN"), TownLabel(p, guest).Named("TOWN")), new LookTargets(p), MessageTypeDefOf.NeutralEvent);
            p.TurnBack();
        }

        /// <summary>The town held or fell while they were there: reward, the fate roll and one letter, then the walk home.</summary>
        private static void GuardOutcome(WorldParty p)
        {
            Pawn guest = Guest(p);
            if (guest == null)
            {
                p.TurnBack();
                return;
            }
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            bool held = p.lw_abroadBattle == AbroadBattle.Held;
            var risk = FighterRisk.For(guest);
            int roll = (held ? risk : risk.Defeat).Roll();
            var town = p.Destination as Settlement;
            string label = TownLabel(p, guest);
            Faction owner = comp.FactionById(p.targetFactionId);
            Faction textOwner = p.lw_battleOwner;
            Faction textAttacker = p.lw_battleAttacker;
            bool threat = p.lw_threatId >= 0; // a town that loses such a fight still stands
            string attacker = p.lw_battleThreat ?? textAttacker?.NameColored.Resolve();
            bool namedBattle = textOwner != null && attacker != null;
            if (held)
            {
                if (town != null) Roots.Notify(town, HomeNews.Helped);
                owner?.TryAffectGoodwillWith(Faction.OfPlayer, T.callHomeGoodwill, canSendMessage: false, canSendHostilityLetter: false, reason: LWHistoryDefOf.LW_DefendedOurTown);
                CompSettlementLife life = town?.GetComponent<CompSettlementLife>();
                if (life != null) life.fame = Mathf.Clamp(life.fame + T.callHomeFame, -1f, 1f);
                ChronicleEventDef def = LWChronicleDefOf.LW_ColonyDefended;
                string chronicleAttacker = namedBattle ? p.lw_battleThreat ?? textAttacker.Name : "LW_CallHome_UnknownAttackers".Translate().Resolve();
                comp.chronicle.Record(def, def.text.Formatted(guest.LabelShort.Named("PAWN"), Faction.OfPlayer.Name.Named("COLONY"), label.Named("SETTLEMENT"), chronicleAttacker.Named("ATTACKER")).Resolve(),
                    Faction.OfPlayer, namedBattle ? textOwner : null, town);
            }
            string deed = held ? "LW_Deed_Homeguard" : threat ? "LW_Deed_HomeguardThreatLost" : "LW_Deed_HomeguardLost";
            string sentence = "LW_CallHome_Unhurt";
            if (roll == 1)
            {
                Mercenaries.Wound(guest);
                sentence = "LW_CallHome_Wounded";
            }
            else if (roll == 2)
            {
                guest.Kill(null);
                sentence = "LW_CallHome_Killed";
                deed = "LW_Deed_HomeguardFell";
            }
            Legends.Add(guest, deed.Translate(label).Resolve());
            TaggedString text;
            if (namedBattle)
                text = (held ? "LW_CallHome_HeldText" : threat ? "LW_CallHome_ThreatLostText" : "LW_CallHome_FellText").Translate(guest.Named("PAWN"), label.Named("TOWN"), attacker.Named("ATTACKER"),
                    textOwner.NameColored.Named("FACTION")) + sentence.Translate(guest.Named("PAWN"));
            else
                text = (held ? "LW_CallHome_HeldUnknownText" : threat ? "LW_CallHome_ThreatLostUnknownText" : "LW_CallHome_FellUnknownText").Translate(guest.Named("PAWN"), label.Named("TOWN"))
                    + sentence.Translate(guest.Named("PAWN"));
            Find.LetterStack.ReceiveLetter((held ? "LW_CallHome_HeldLabel" : threat ? "LW_CallHome_ThreatLostLabel" : "LW_CallHome_FellLabel").Translate(label), text, held && roll != 2 ? LetterDefOf.PositiveEvent : LetterDefOf.NegativeEvent,
                new LookTargets(p), namedBattle ? textOwner : null);
            p.TurnBack();
        }

        // ---- Removal -----------------------------------------------------------------------------------------------

        /// <summary>The mod is being removed from the save: open calls are answered without resentment, and colonists away with
        /// a party (a trip or a mercenary contract) walk back into the colony.</summary>
        internal static void Notify_PreparedForRemoval(LivingWorldComponent comp)
        {
            foreach (Letter l in Find.LetterStack.LettersListForReading)
                if (l is ChoiceLetter_CallHome c) c.answered = true;
            foreach (WorldParty p in WorldParty.All.ToArray())
            {
                if (p.Destroyed || p.Faction != Faction.OfPlayer || p.GetDirectlyHeldThings() is not ThingOwner held || !held.Any(t => t is Pawn || t is Corpse)) continue;
                RecoverPassengers(p);
            }
        }

        internal static void RecoverPassengers(WorldParty p) => p.RecoverPassengers(p.PlayerHome());

        internal static void ResetStatics()
        {
            StatTrips = StatTaught = StatLearned = StatThreatsRooted = StatCalls = StatCallsTooFarMarch = StatCallsTooFarCamp = StatGuardBattles = 0;
            TestColonyTech = null;
            TestAlwaysInTime = TestNoSpare = false;
            techTick = -1;
        }

        // ---- The Region page ---------------------------------------------------------------------------------------

        /// <summary>One line of the Region page's open matters for a trip, and when the colonist is back at work (an estimate
        /// while they are away).</summary>
        internal static string MatterText(WorldParty p, int now, out string due, out int dueTick)
        {
            Pawn guest = p.Passengers.FirstOrDefault();
            string who = guest?.LabelShort ?? "?";
            string town = TownLabel(p, guest);
            var m = (EnvoyMission)p.mission;
            string key;
            int back;
            if (p.phase == PartyPhase.Returning)
            {
                key = "LW_Matter_AbroadReturning";
                back = p.TicksToArrive();
            }
            else if (p.lw_abroadSince < 0)
            {
                key = "LW_Matter_AbroadGoing";
                back = p.TicksToArrive() * 2 + StayTicks(m);
            }
            else
            {
                key = m == EnvoyMission.PlayerTeach ? "LW_Matter_AbroadTeach" : m == EnvoyMission.PlayerLearn ? "LW_Matter_AbroadLearn" : "LW_Matter_AbroadGuard";
                // Nobody leaves a town behind shut gates, not even at the end of the stay.
                back = Mathf.Max(0, p.lw_abroadUntil - now, Sickness.OpensIn((p.Destination as Settlement)?.GetComponent<CompSettlementLife>())) + p.TicksToArrive();
            }
            due = "LW_Matter_AbroadDue".Translate(back.ToStringTicksToPeriod(allowSeconds: false)).Resolve();
            dueTick = now + back;
            return key.Translate(who.Named("PAWN"), town.Named("TOWN")).Resolve();
        }

        // ---- The gizmo and its menu --------------------------------------------------------------------------------

        internal static IEnumerable<Gizmo> Gizmos(CompSettlementLife life)
        {
            Settlement town = life.Settlement;
            Faction f = town.Faction;
            if (!life.Active || f == null || f.IsPlayer || f.defeated || !f.HasGoodwill || f.HostileTo(Faction.OfPlayer)) yield break;
            var cmd = new Command_Action
            {
                defaultLabel = "LW_Abroad_Gizmo".Translate(),
                defaultDesc = "LW_Abroad_GizmoDesc".Translate(town.Label),
                icon = LWIcons.SendAbroad,
                action = () => OpenMenu(town),
            };
            AbroadOffer offer = Offer(town);
            if (offer.cannot != null) cmd.Disable(offer.cannot);
            yield return cmd;
        }

        private static IEnumerable<Pawn> Colonists()
        {
            foreach (Map map in Find.Maps)
                if (map.IsPlayerHome && map.Parent is Settlement)
                    foreach (Pawn p in map.mapPawns.FreeAdultColonistsSpawned)
                        yield return p;
        }

        /// <summary>The walking ticks of the colony's envoy party from the colonist's map to the town, as the party would estimate it;
        /// offer dialogs and the hire plea use it before launch; a launched party's TicksToArrive starts from the same number.</summary>
        internal static int PartyEta(Pawn p, Settlement town) =>
            Mathf.RoundToInt(Find.WorldGrid.ApproxDistanceInTiles(p.MapHeld.Tile, town.Tile) * LWPartyDefOf.LW_Envoy.ticksPerTile * 1.3f);

        internal static List<FloatMenuOption> MenuOptions(Settlement town)
        {
            var options = new List<FloatMenuOption>();
            AbroadOffer offer = Offer(town);
            if (offer.kind == AbroadKind.None) return options;
            Faction f = town.Faction;
            List<Pawn> list = Colonists().Where(p => CanSend(p, false) && Reaches(p, town)).ToList();
            if (list.Count == 0 || !list.Any(Spare))
            {
                options.Add(new FloatMenuOption("LW_Abroad_MenuNone".Translate(), null));
                return options;
            }
            int days = offer.kind == AbroadKind.Teach ? T.abroadTeachDays : T.abroadLearnDays;
            IEnumerable<Pawn> ordered = offer.kind == AbroadKind.Teach ? list.OrderByDescending(TeachLevel) : list.OrderByDescending(p => Level(p, offer.skill));
            foreach (Pawn pawn in ordered)
            {
                Pawn p = pawn;
                if (offer.kind == AbroadKind.Teach)
                {
                    SkillDef skill = TeachSkill(p);
                    if (TeachLevel(p) < T.abroadTeachMinLevel)
                    {
                        options.Add(new FloatMenuOption("LW_Abroad_MenuTeachLow".Translate(p.Named("PAWN"), skill.label.Named("SKILL"), TeachLevel(p).Named("LEVEL"), T.abroadTeachMinLevel.Named("MIN")), null));
                        continue;
                    }
                    TechLevel next = NextAge(f);
                    string amount = TeachAmount(p, offer.gap).ToStringPercent();
                    options.Add(new FloatMenuOption("LW_Abroad_MenuTeach".Translate(p.Named("PAWN"), skill.label.Named("SKILL"), TeachLevel(p).Named("LEVEL"), days.Named("DAYS"), amount.Named("AMOUNT"),
                        next.ToStringHuman().Named("TECH")), () => Confirm(p, town, EnvoyMission.PlayerTeach, offer)));
                }
                else
                {
                    SkillRecord rec = p.skills?.GetSkill(offer.skill);
                    if (rec == null || rec.TotallyDisabled) continue;
                    int xp = Mathf.RoundToInt(KeptXp(rec, LearnXp(p, offer.skill, offer.gap, days, full: true)));
                    options.Add(new FloatMenuOption("LW_Abroad_MenuLearn".Translate(p.Named("PAWN"), offer.skill.label.Named("SKILL"), days.Named("DAYS"), xp.Named("XP")),
                        () => Confirm(p, town, EnvoyMission.PlayerLearn, offer)));
                }
            }
            if (options.Count == 0) options.Add(new FloatMenuOption("LW_Abroad_MenuNone".Translate(), null));
            return options;
        }

        private static void OpenMenu(Settlement town)
        {
            List<FloatMenuOption> options = MenuOptions(town);
            if (options.Count > 0) Find.WindowStack.Add(new FloatMenu(options));
        }

        private static void Confirm(Pawn p, Settlement town, EnvoyMission m, AbroadOffer offer)
        {
            Faction f = town.Faction;
            string eta = PartyEta(p, town).ToStringTicksToPeriod();
            int days = m == EnvoyMission.PlayerTeach ? T.abroadTeachDays : T.abroadLearnDays;
            TaggedString text = m == EnvoyMission.PlayerTeach
                ? "LW_Abroad_ConfirmTeach".Translate(p.Named("PAWN"), town.Label.Named("TOWN"), eta.Named("ETA"), days.Named("DAYS"), f.NameColored.Named("FACTION"), NextAge(f).ToStringHuman().Named("TECH"))
                : "LW_Abroad_ConfirmLearn".Translate(p.Named("PAWN"), town.Label.Named("TOWN"), eta.Named("ETA"), offer.skill.label.Named("SKILL"), days.Named("DAYS"));
            text += "LW_Abroad_ConfirmAway".Translate(p.Named("PAWN"));
            Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation(text, () => Send(p, town, m)));
        }
    }

    /// <summary>A colonist's home town is attacked: let them go and defend it (a party carries them there and the town's
    /// defence is stronger while they are there), keep them, or postpone; silence refuses. It is about a war band or about a town threat.</summary>
    public class ChoiceLetter_CallHome : ChoiceLetter_Fighter
    {
        protected override Pawn Fighter => pawn;
        public Pawn pawn;
        public int townId = -1, ownerId = -1, bandId = -1, lw_threatId = -1;
        public string townName;
        public bool answered;

        public override IEnumerable<DiaOption> Choices
        {
            get
            {
                if (ArchivedOnly)
                {
                    yield return Option_Close;
                    yield break;
                }
                string name = pawn?.LabelShort ?? "?";
                string cannot = Abroad.CannotGo(this);
                var go = new DiaOption("LW_CallHome_Go".Translate(name))
                {
                    action = () =>
                    {
                        // A lapsed call closes silently. A refused dispatch remains available.
                        if (Abroad.Moot(this)) answered = true;
                        else Abroad.Go(this);
                        if (answered) Find.LetterStack.RemoveLetter(this);
                    },
                    resolveTree = true,
                };
                if (cannot != null) go.Disable(cannot);
                yield return go;
                yield return new DiaOption("LW_CallHome_Refuse".Translate(name))
                {
                    action = () =>
                    {
                        Abroad.Refuse(this, silent: false);
                        Find.LetterStack.RemoveLetter(this);
                    },
                    resolveTree = true,
                };
                yield return Option_Postpone;
            }
        }

        public override void Removed()
        {
            base.Removed();
            if (answered) return;
            try
            {
                Abroad.Refuse(this, silent: true);
            }
            catch (System.Exception e)
            {
                answered = true;
                LWLog.ErrorOnce("abroad refusal: " + e, 0x4c570b16);
            }
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_References.Look(ref pawn, "pawn");
            Scribe_Values.Look(ref townId, "lw_town", -1);
            Scribe_Values.Look(ref townName, "lw_townName");
            Scribe_Values.Look(ref ownerId, "lw_owner", -1);
            Scribe_Values.Look(ref bandId, "lw_band", -1);
            Scribe_Values.Look(ref lw_threatId, "lw_threatId", -1);
            Scribe_Values.Look(ref answered, "lw_answered");
        }
    }
}
