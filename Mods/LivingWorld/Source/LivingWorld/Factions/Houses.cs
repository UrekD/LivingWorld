using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld
{
    /// <summary>One ruling-house episode: surname, people, seat, current head and known heir.</summary>
    public class HouseRecord : IExposable
    {
        public int id = -1;
        public string house;
        public int factionId = -1;
        public int seatId = -1;
        public int leaderId = -1;
        public int heirId = -1;

        public bool Alive(LivingWorldComponent comp) =>
            comp != null && !comp.preparedForRemoval && comp.FactionById(factionId) is { defeated: false };

        public Figure HeirFigure(LivingWorldComponent comp)
        {
            if (comp?.figures == null) return null;
            foreach (Figure f in comp.figures)
                if (f != null && f.id == heirId) return f;
            return null;
        }

        /// <summary>The person's most senior title, read only with Royalty active.</summary>
        internal static string TitleOf(Pawn p)
        {
            if (!ModsConfig.RoyaltyActive || p?.royalty?.MostSeniorTitle?.def is not { } title) return "";
            return title.GetLabelFor(p) ?? "";
        }

        /// <summary>The person holds a title of this people now; without Royalty nobody does.</summary>
        internal static bool HasTitleOf(Pawn p, Faction f) => ModsConfig.RoyaltyActive && f != null && p?.royalty?.GetCurrentTitle(f) != null;

        /// <summary>The seat line for a named ruler; a single-named ruler has no house line.</summary>
        public string SeatLine(LivingWorldComponent comp)
        {
            if (comp == null || !Alive(comp)) return "";
            FactionState fs = comp.ExistingStateFor(comp.FactionById(factionId));
            if (RulerName(fs) is not { } ruler) return "";
            Figure heirFigure = LivingWorldMod.Settings.figures && Houses.HeirAlive(comp, this) ? HeirFigure(comp) : null;
            string heir = heirFigure is { } h && h.pawn != fs.faction.leader && !h.name.NullOrEmpty() ? h.name : null;
            return heir != null
                ? "LW_Seats_Line_Heir".Translate(fs.house, ruler, heir).Resolve()
                : "LW_Seats_Line".Translate(fs.house, ruler).Resolve();
        }

        /// <summary>The ruler with their title; null when they do not bear the name of this house.</summary>
        private string RulerName(FactionState fs)
        {
            Pawn leader = fs?.faction?.leader;
            if (fs == null || fs.lw_houseId != id || string.IsNullOrEmpty(fs.house)
                || leader?.Name is not NameTriple { IsValid: true } name || name.Last != fs.house) return null;
            string title = TitleOf(leader);
            return (title.NullOrEmpty() ? "" : title + " ") + leader.Name.ToStringFull;
        }

        /// <summary>Whom an oath to this house names: "Theophas Choumnos of House Choumnos", or only the house.</summary>
        internal string Lord(LivingWorldComponent comp) =>
            (RulerName(comp.ExistingStateFor(comp.FactionById(factionId))) is { } ruler ? "LW_Oath_Ruler".Translate(ruler, house) : "LW_Oath_House".Translate(house)).Resolve();

        public void ExposeData()
        {
            Scribe_Values.Look(ref id, "id", -1);
            Scribe_Values.Look(ref house, "house");
            Scribe_Values.Look(ref factionId, "faction", -1);
            Scribe_Values.Look(ref seatId, "seat", -1);
            Scribe_Values.Look(ref leaderId, "leader", -1);
            Scribe_Values.Look(ref heirId, "heir", -1);
        }
    }

    /// <summary>Live seat and heir records, reconciled after the other daily systems.</summary>
    public static class Houses
    {
        private const int DailyHeirAttempts = 2;

        /// <summary>The record of this exact house episode, or null.</summary>
        public static HouseRecord For(FactionState fs)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp?.lw_houses == null || fs == null || string.IsNullOrEmpty(fs.house) || fs.lw_houseId < 0) return null;
            foreach (HouseRecord r in comp.lw_houses)
                if (r != null && r.id == fs.lw_houseId && r.factionId == fs.factionId && r.house == fs.house) return r;
            return null;
        }

        /// <summary>The house of this id while it rules its people; with <paramref name="deposed"/> also one that lost the rule today and may yet split away.</summary>
        internal static HouseRecord ById(LivingWorldComponent comp, int id, bool deposed = false)
        {
            if (comp?.lw_houses == null || id < 0) return null;
            foreach (HouseRecord r in comp.lw_houses)
            {
                if (r == null || r.id != id || !r.Alive(comp)) continue;
                FactionState fs = comp.ExistingStateFor(comp.FactionById(r.factionId));
                return For(fs) == r || deposed && PendingOld(fs, r) ? r : null;
            }
            return null;
        }

        /// <summary>The town the house rules from now, also when its seat fell since the last daily step; null when its people hold no town.</summary>
        internal static Settlement SeatTown(LivingWorldComponent comp, HouseRecord record)
        {
            if (comp.ExistingStateFor(comp.FactionById(record.factionId)) is not { } fs) return null;
            if (LivingWorldComponent.WorldObjectById(record.seatId) is Settlement seat && seat.Faction == fs.faction) return seat;
            return LivingWorldComponent.WorldObjectById(SeatOf(fs)) as Settlement;
        }

        /// <summary>A retired heir who was the ruler is marked dead by the ruler's own chronicle entry, not a second figure entry.</summary>
        internal static void Notify_RulerDied(LivingWorldComponent comp, FactionState fs, Pawn leader)
        {
            if (comp?.figures == null || leader == null || !leader.Dead) return;
            HouseRecord record = For(fs);
            if (record == null || record.leaderId != leader.thingIDNumber) return;
            foreach (Figure figure in comp.figures)
                if (figure?.pawn == leader && figure.role == FigureRole.Heir && figure.status == FigureStatus.Retired)
                    figure.status = FigureStatus.Dead;
        }

        /// <summary>The known heir of the house whose seat this town is, or null.</summary>
        internal static Figure HeirAt(TownStory story)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            HouseRecord record = story?.town?.Faction is { } holder ? For(comp?.ExistingStateFor(holder)) : null;
            return record != null && record.seatId == story.town.ID && HeirAlive(comp, record) ? record.HeirFigure(comp) : null;
        }

        /// <summary>The seat line only on the town that is the record's seat.</summary>
        internal static string SeatLine(TownStory story)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp?.lw_houses == null || story?.town?.Faction is not Faction holder) return null;
            HouseRecord record = For(comp.ExistingStateFor(holder));
            if (record == null || record.seatId != story.town.ID) return null;
            return record.SeatLine(comp);
        }

        /// <summary>Make missing records once; old saves supply only the surname already in their faction state.</summary>
        internal static void Reconcile(LivingWorldComponent comp)
        {
            if (comp == null || comp.preparedForRemoval || SimClock.InHistory || Tuning.Inert
                || !LivingWorldStartup.SimulationReady) return;
            if (comp.heirDay != GenDate.DaysPassed)
            {
                comp.heirDay = GenDate.DaysPassed;
                comp.heirAttempts = 0;
            }
            comp.lw_houses?.RemoveAll(r =>
            {
                if (r == null) return true;
                FactionState fs = comp.ExistingStateFor(comp.FactionById(r.factionId));
                if (r.Alive(comp) || PendingOld(fs, r)) return false;
                RetireHeir(comp, r);
                return true;
            });
            // Resume after the last attempt, including a failure. Still check every seat and succession today.
            int count = comp.factionStates.Count;
            int start = comp.nextHeirIndex >= 0 && comp.nextHeirIndex < count ? comp.nextHeirIndex : 0;
            for (int offset = 0; offset < count; offset++)
            {
                int i = (start + offset) % count;
                FactionState fs = comp.factionStates[i];
                try
                {
                    if (fs?.faction == null || fs.faction.defeated)
                    {
                        RemoveFor(comp, fs);
                        if (fs != null) fs.lw_houseId = -1;
                        continue;
                    }
                    if (string.IsNullOrEmpty(fs.house))
                    {
                        RemoveFor(comp, fs);
                        fs.lw_houseId = -1;
                        continue;
                    }
                    int seat = SeatOf(fs);
                    if (seat < 0)
                    {
                        RemoveFor(comp, fs);
                        fs.lw_houseId = -1;
                        continue;
                    }
                    if (!EnsureHouseId(comp, fs)) continue;
                    HouseRecord record = For(fs);
                    if (record == null)
                    {
                        RemoveFor(comp, fs);
                        record = NewRecord(comp, fs);
                    }
                    if (record == null) continue;
                    record.seatId = seat;
                    record.leaderId = fs.faction.leader?.thingIDNumber ?? -1;
                    Figure previous = record.HeirFigure(comp);
                    bool rulerWasHeir = previous?.pawn != null && previous.pawn == fs.faction.leader;
                    if (rulerWasHeir)
                    {
                        RetireHeir(comp, record);
                        record.heirId = -1;
                    }
                    if (!HeirAlive(comp, record))
                    {
                        if (!rulerWasHeir) RetireHeir(comp, record);
                        record.heirId = -1;
                        if (comp.heirAttempts >= DailyHeirAttempts || !CanMakeHeir(comp, fs, record)) continue;
                        Pawn leader = fs.faction.leader;
                        if (!HeirLimits(leader.kindDef, leader.ageTracker.AgeBiologicalYearsFloat, fs.faction.ideos?.PrimaryIdeo?.SupremeGender,
                            out FloatRange ages, out Gender? gender)) continue;
                        comp.heirAttempts++;
                        comp.nextHeirIndex = (i + 1) % count;
                        record.heirId = MakeHeir(comp, fs, record, ages, gender)?.id ?? -1;
                    }
                    else if (previous.homeId != seat && LivingWorldComponent.WorldObjectById(seat) is Settlement home)
                        (previous.homeId, previous.homeName) = (seat, home.Label); // the court moves with the seat
                }
                catch (System.Exception e)
                {
                    LWLog.ErrorOnce($"the seat of {fs?.faction?.Name} failed, the others go on: {e}",
                        Gen.HashCombineInt(0x4c570e06, fs?.factionId ?? 0));
                }
            }
            HashSet<int> namedHeirs = new();
            if (comp.lw_houses != null)
                foreach (HouseRecord record in comp.lw_houses)
                    if (record != null && record.heirId >= 0) namedHeirs.Add(record.heirId);
            if (comp.figures != null)
                foreach (Figure figure in comp.figures)
                    if (figure?.role == FigureRole.Heir && figure.status == FigureStatus.Active
                        && !namedHeirs.Contains(figure.id)) figure.status = FigureStatus.Retired;
        }

        private static bool EnsureHouseId(LivingWorldComponent comp, FactionState fs)
        {
            if (fs?.faction == null || string.IsNullOrEmpty(fs.house) || fs.lw_houseId >= 0) return true;
            if (!comp.HasIds(1)) return false;
            fs.lw_houseId = comp.NextId();
            return true;
        }

        private static void RetireHeir(LivingWorldComponent comp, HouseRecord record)
        {
            Figure heir = record?.HeirFigure(comp);
            if (heir?.role == FigureRole.Heir && heir.status == FigureStatus.Active && !Wards.HeirStays(comp, record)) heir.status = FigureStatus.Retired;
        }

        private static bool PendingOld(FactionState fs, HouseRecord record) =>
            fs?.faction is { defeated: false } && fs.pendingNewHouse && fs.pendingOldHouse == record.house;

        private static void RemoveFor(LivingWorldComponent comp, FactionState fs)
        {
            if (comp.lw_houses == null || fs == null) return;
            foreach (HouseRecord r in comp.lw_houses)
                if (r != null && r.factionId == fs.factionId) RetireHeir(comp, r);
            comp.lw_houses.RemoveAll(r => r != null && r.factionId == fs.factionId && !PendingOld(fs, r));
        }

        private static HouseRecord NewRecord(LivingWorldComponent comp, FactionState fs)
        {
            if (fs.lw_houseId < 0) return null;
            comp.lw_houses ??= new List<HouseRecord>();
            var record = new HouseRecord { id = fs.lw_houseId, house = fs.house, factionId = fs.factionId };
            comp.lw_houses.Add(record);
            return record;
        }

        /// <summary>A seceding people carries the matching episode; the old people can start a new one if it remains.</summary>
        internal static void Carry(FactionState from, FactionState to, string house)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp?.lw_houses == null || comp.preparedForRemoval || SimClock.InHistory || Tuning.Inert
                || from?.faction == null || to?.faction == null || from == to
                || from.factionId == to.factionId || string.IsNullOrEmpty(house) || to.house != house) return;
            HouseRecord record = null;
            foreach (HouseRecord r in comp.lw_houses)
                if (r != null && r.factionId == from.factionId && r.house == house)
                {
                    record = r;
                    break;
                }
            if (record == null) return;
            RemoveFor(comp, to);
            if (!Wards.HeirStays(comp, record)) // an heir who lives with the colony goes with his house; one at home stays with the old people
            {
                RetireHeir(comp, record);
                record.heirId = -1;
            }
            record.factionId = to.factionId;
            to.lw_houseId = record.id;
            if (from.lw_houseId == record.id) from.lw_houseId = -1;
        }

        /// <summary>A spawned ruler's own town, a registered home, then the capital or another active town.</summary>
        private static int SeatOf(FactionState fs)
        {
            Pawn ruler = fs.faction?.leader;
            if (ruler?.Spawned == true && ruler.MapHeld?.Parent is Settlement home
                && home.Faction == fs.faction && !home.Destroyed) return home.ID;
            if (Figures.Of(ruler) is { } figure
                && LivingWorldComponent.WorldObjectById(figure.homeId) is Settlement figureHome
                && figureHome.Faction == fs.faction && !figureHome.Destroyed) return figureHome.ID;
            Settlement capital = SettlementOps.CapitalOf(fs.faction);
            if (capital != null) return capital.ID;
            foreach (CompSettlementLife s in fs.settlements)
                if (s.Active && s.Settlement.Faction == fs.faction && !s.Settlement.Destroyed) return s.Settlement.ID;
            // A people that split away today is in the daily lists only tomorrow: without this its house would lose record and heir.
            foreach (Settlement s in Find.WorldObjects.Settlements)
                if (s.Faction == fs.faction && !s.Destroyed && s.GetComponent<CompSettlementLife>()?.Active == true) return s.ID;
            return -1;
        }

        internal static bool HeirAlive(LivingWorldComponent comp, HouseRecord record)
        {
            Figure heir = record.HeirFigure(comp);
            if (heir != null && Wards.HeirAway(comp, record)) return true;
            return heir != null && heir.role == FigureRole.Heir && heir.Alive && !heir.pawn.IsMutant && heir.pawn.DevelopmentalStage.Adult()
                && heir.pawn.Faction != null && heir.pawn.Faction.loadID == record.factionId
                && (heir.pawn.Spawned || Find.WorldPawns.Contains(heir.pawn))
                && heir.pawn.Name is NameTriple { IsValid: true } name && name.Last == record.house;
        }

        private static bool CanMakeHeir(LivingWorldComponent comp, FactionState fs, HouseRecord record)
        {
            if (!LivingWorldMod.Settings.figures || !comp.HasIds(1)) return false;
            Pawn leader = fs?.faction?.leader;
            if (leader?.Name is not NameTriple { IsValid: true } name || name.Last != fs.house || leader.kindDef == null) return false;
            return LivingWorldComponent.WorldObjectById(record.seatId) is Settlement seat
                && seat.Faction == fs.faction && !seat.Destroyed;
        }

        // Fixed ages bypass the generator's kind and life-stage checks. Keep the house's usual age range within both.
        internal static bool HeirLimits(PawnKindDef kind, float rulerAge, Gender? preferred, out FloatRange ages, out Gender? gender)
        {
            ages = default;
            gender = null;
            if (kind?.race?.race is not { } race || race.lifeStageAges == null) return false;
            Gender? required = !race.hasGenders ? Gender.None : race.forceGender == Gender.None ? null : race.forceGender;
            if (required.HasValue && kind.fixedGender.HasValue && kind.fixedGender != required) return false;
            gender = kind.fixedGender ?? required ?? (preferred == Gender.None ? null : preferred);

            float min = UnityEngine.Mathf.Max(18f, kind.minGenerationAge);
            float max = UnityEngine.Mathf.Min(UnityEngine.Mathf.Max(19f, rulerAge - 18f), kind.maxGenerationAge);
            for (int i = 0; i < race.lifeStageAges.Count; i++)
            {
                LifeStageAge stage = race.lifeStageAges[i];
                if (stage?.def == null || !stage.def.developmentalStage.Adult()) continue;
                float start = UnityEngine.Mathf.Max(min, stage.minAge);
                float next = i + 1 == race.lifeStageAges.Count ? float.PositiveInfinity : race.lifeStageAges[i + 1].minAge;
                if (start > max || start >= next) continue;
                ages = new FloatRange(start, UnityEngine.Mathf.Min(max, next));
                return true;
            }
            return false;
        }

        /// <summary>Make a same-surname Figure inside this house's own seeded random scope.</summary>
        private static Figure MakeHeir(LivingWorldComponent comp, FactionState fs, HouseRecord record, FloatRange ages, Gender? fixedGender)
        {
            Pawn leader = fs.faction.leader;
            PawnKindDef kind = leader.kindDef;
            Settlement seat = LivingWorldComponent.WorldObjectById(record.seatId) as Settlement;
            Rand.PushState(Rulers.TraitSeed(fs, leader));
            try
            {
                Pawn pawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(kind, fs.faction, PawnGenerationContext.NonPlayer,
                    forceGenerateNewPawn: true, canGeneratePawnRelations: false, forbidAnyTitle: true,
                    fixedGender: fixedGender,
                    fixedBiologicalAge: ages.RandomInRange));
                if (pawn == null || pawn.Dead || pawn.Discarded || pawn.Destroyed || pawn.Faction != fs.faction
                    || pawn.kindDef != kind || pawn.def != kind.race || pawn.ageTracker == null || !pawn.DevelopmentalStage.Adult()
                    || !ages.Includes(pawn.ageTracker.AgeBiologicalYearsFloat) || fixedGender.HasValue && pawn.gender != fixedGender) return null;
                string full = pawn.Name?.ToStringFull;
                if (full.NullOrEmpty()) return null;
                if (pawn.Name is NameTriple generated)
                {
                    string nick = generated.Nick == generated.Last ? fs.house : generated.Nick == generated.First ? null : generated.Nick;
                    pawn.Name = new NameTriple(generated.First, nick, fs.house);
                }
                else pawn.Name = new NameTriple(full, null, fs.house);
                if (!Find.WorldPawns.Contains(pawn)) Find.WorldPawns.PassToWorld(pawn);
                Figure figure = Figures.Register(pawn, FigureRole.Heir, seat);
                if (figure != null) figure.name = pawn.Name.ToStringFull;
                return figure;
            }
            finally
            {
                Rand.PopState();
            }
        }

        /// <summary>On a ruler's death, replace the game's pick with the heir when the house roll succeeds.</summary>
        internal static bool? PreferHeir(Faction faction, FactionState fs, bool knownBefore)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (Rulers.DeathLeader == null || SimClock.InHistory || Tuning.Inert || comp == null || string.IsNullOrEmpty(fs?.house)) return null;
            Pawn chosen = faction?.leader;
            if (chosen == null || RememberMeCompat.Returned(chosen)) return null; // the colony knows them: they rule, under their own name
            HouseRecord record = For(fs);
            if (record == null || !HeirAlive(comp, record)) return null;
            Pawn heir = record.HeirFigure(comp).pawn;
            if (heir == chosen) return null;
            if (knownBefore || heir.Faction != faction || Wards.HeirAway(comp, record)) return null;
            NameTriple name = chosen.Name as NameTriple;
            string own = name != null && name.IsValid ? name.Last : null;
            bool? roll = null;
            if (own != fs.house)
            {
                if (own == null || knownBefore || !Rulers.Renameable(chosen, SimClock.InHistory && !Tuning.Inert)) return null;
                roll = Rand.Chance(0.65f);
                if (!roll.Value) return false;
            }
            if (chosen.relations != null) chosen.relations.everSeenByPlayer = false;
            Crown(faction, heir);
            return true;
        }

        /// <summary>The heir leads this people from now on, with the title of whoever led it.</summary>
        internal static void Crown(Faction faction, Pawn heir)
        {
            Pawn before = faction.leader;
            if (before == heir) return;
            faction.leader = heir;
            if (before == null) return;
            Find.WorldPawns.ForcefullyKeptPawns.Remove(before);
            if (ModsConfig.RoyaltyActive && before.royalty?.GetCurrentTitle(faction) is { } title
                && heir.royalty != null)
            {
                heir.royalty.SetTitle(faction, title, grantRewards: false, sendLetter: false);
                before.royalty.SetTitle(faction, null, grantRewards: false, sendLetter: false);
            }
        }

        /// <summary>Prepared removal carries neither house records nor their heir figures.</summary>
        internal static void Notify_PreparedForRemoval(LivingWorldComponent comp)
        {
            if (comp == null) return;
            comp.lw_houses = null;
            comp.heirDay = int.MinValue;
            comp.heirAttempts = comp.nextHeirIndex = 0;
            comp.figures?.RemoveAll(f => f != null && f.role == FigureRole.Heir);
            Figures.ResetCache();
        }
    }
}
