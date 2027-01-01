using System.Linq;
using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// Factions learn: know-how can rise above the faction's kind (up to two ages, never past Ultra) — prosperity drives it
    /// slowly, trade faster, taking an advanced town gives a jump, famine sets it back. The kind (def) never changes.
    /// </summary>
    public static class KnowHow
    {
        public const int MaxBonus = 2;
        /// <summary>Per day at full prosperity factor, alone: an age in about six to seven years at ordinary prosperity.</summary>
        public const float BaseGain = 0.004f;
        /// <summary>Per day with full contact (trade) with a more advanced faction: an age in about three years together.</summary>
        public const float ContactGain = 0.004f;

        public static TechLevel Effective(Faction f)
        {
            if (f?.def == null) return TechLevel.Undefined;
            return Effective(f, LivingWorldComponent.Instance?.StateFor(f)?.techBonus ?? 0);
        }

        private static TechLevel Effective(Faction f, int bonus)
        {
            TechLevel baseTech = f.def.techLevel;
            if (bonus <= 0 || baseTech < TechLevel.Neolithic) return baseTech;
            // World Tech Level's cap (Archotech without it): never below the faction's own kind.
            return (TechLevel)Mathf.Min(Mathf.Min((int)baseTech + bonus, (int)TechLevel.Ultra), Mathf.Max((int)baseTech, (int)WtlCompat.Cap(f)));
        }

        /// <summary>The ages the faction stands above its kind: the learned bonus, held to the world's level under World Tech Level.</summary>
        internal static int EffectiveBonus(Faction f)
        {
            int bonus = LivingWorldComponent.Instance?.StateFor(f)?.techBonus ?? 0;
            return WtlCompat.Active && f?.def != null ? Mathf.Max(0, (int)Effective(f) - (int)f.def.techLevel) : bonus;
        }

        internal static bool CanLearn(FactionState fs) =>
            fs.faction != null && !fs.faction.defeated && fs.faction.def.techLevel >= TechLevel.Neolithic && fs.techBonus < MaxBonus
            && (int)fs.faction.def.techLevel + fs.techBonus < (int)TechLevel.Ultra
            && (int)fs.faction.def.techLevel + fs.techBonus < (int)WtlCompat.Cap(fs.faction);

        /// <summary>The setting that freezes know-how: off, nothing advances (daily step, a captured town, a colonist teaching); the ages learned stay.</summary>
        private static bool Learning => LivingWorldMod.Settings.factionsLearn;

        public static void DailyStep(LivingWorldComponent comp, float pace)
        {
            if (!Learning) return;
            foreach (FactionState fs in comp.factionStates)
            {
                if (!CanLearn(fs) || fs.settlements.Count == 0) continue;
                float prosperity = 0f, hunger = 0f;
                foreach (CompSettlementLife s in fs.settlements)
                {
                    prosperity += s.prosperity;
                    hunger += s.hunger;
                }
                prosperity /= fs.settlements.Count;
                hunger /= fs.settlements.Count;
                // Contact: trade with factions that know more.
                TechLevel mine = Effective(fs.faction);
                float contact = 0f;
                foreach (FactionState o in comp.livingStates)
                    if (o != fs && o.faction != null && Effective(o.faction) > mine)
                        contact += Diplomacy.TradeBetween(comp, fs.faction, o.faction) / 2000f;
                // A dark age slows learning (what the faction still learns from advanced neighbours too); the knock-on of a famine is not slowed.
                float learn = !Tuning.Inert && InDarkAge(fs) ? Tuning.T.darkAgeLearnFactor : 1f;
                float gain = BaseGain * Mathf.Clamp01((prosperity - 0.35f) / 0.4f) * learn + ContactGain * Mathf.Min(1f, contact) * learn - (hunger > 0.15f ? 0.002f : 0f);
                fs.techProgress = Mathf.Max(0f, fs.techProgress + gain * pace);
                if (fs.techProgress >= 1f) Advance(comp, fs);
            }
            if (Tuning.Inert) return;
            // What a faction loses: a collapse, years of poverty. Frozen with the learning (the setting off keeps every age as it is).
            foreach (FactionState fs in comp.factionStates) Regress(comp, fs);
            EraStep(comp);
        }

        /// <summary>The faction is in a dark age (<see cref="Collapse"/>): it learns slowly until it ends.</summary>
        internal static bool InDarkAge(FactionState fs) => fs.darkAgeUntilTick != FactionState.Never && SimClock.Now < fs.darkAgeUntilTick;

        private static float FamineShare(FactionState fs)
        {
            int hungry = 0;
            foreach (CompSettlementLife s in fs.settlements)
                if (s.famineDays > 0) hungry++;
            return fs.settlements.Count == 0 ? 0f : hungry / (float)fs.settlements.Count;
        }

        /// <summary>
        /// Daily, per faction: the window of towns the collapse is measured against (its peak within <c>collapseWindowYears</c>),
        /// and once a year the checks: a collapse when the faction lost <c>collapseTownShare</c> of its peak towns, or its
        /// capital fell in a famine; and the slow decay of a faction poor for <c>decayYears</c> in a row.
        /// </summary>
        /// <summary>Tests: the yearly checks of <see cref="Regress"/> run on any day.</summary>
        internal static bool TestEveryDayIsYearly;

        /// <summary>Tests: one day of the faction's regression checks (collapse, decay).</summary>
        internal static void TestRegress(LivingWorldComponent comp, FactionState fs) => Regress(comp, fs);

        /// <summary>Tests: the world's age check for this year, even when it ran already.</summary>
        internal static void TestEra(LivingWorldComponent comp)
        {
            lastEraYear = int.MinValue;
            EraStep(comp);
        }

        private static void Regress(LivingWorldComponent comp, FactionState fs)
        {
            Faction f = fs.faction;
            if (f == null || f.defeated || fs.settlements.Count == 0) return;
            LivingWorldTuningDef t = Tuning.T;
            int now = SimClock.Now, towns = fs.settlements.Count;
            long window = (long)t.collapseWindowYears * GenDate.TicksPerYear;
            if (fs.windowStartTick == FactionState.Never || FactionState.Since(now, fs.windowStartTick) > window)
            {
                fs.windowStartTick = now;
                fs.townsAtWindowStart = towns;
            }
            else if (towns > fs.townsAtWindowStart) fs.townsAtWindowStart = towns;
            if (!TestEveryDayIsYearly && (GenDate.DayOfYear(SimClock.TicksAbs, 0f) + fs.factionId) % GenDate.DaysPerYear != 0) return;
            if (t.collapseTownShare > 0f && !InDarkAge(fs))
            {
                int peak = fs.townsAtWindowStart, lost = peak - towns;
                if (peak >= t.collapseMinTowns && lost >= Mathf.CeilToInt(t.collapseTownShare * peak))
                {
                    Collapse(comp, fs, "towns:" + lost);
                    return;
                }
                if (fs.capitalFellTick != FactionState.Never && FactionState.Since(now, fs.capitalFellTick) <= window && FamineShare(fs) > t.collapseFamineShare)
                {
                    Collapse(comp, fs, "capital");
                    return;
                }
            }
            if (t.decayYears <= 0) return;
            float prosperity = 0f;
            foreach (CompSettlementLife s in fs.settlements) prosperity += s.prosperity;
            prosperity /= towns;
            fs.poorYears = prosperity < t.decayProsperity ? fs.poorYears + 1 : 0;
            if (fs.poorYears < t.decayYears) return;
            if (fs.techProgress > 0.0001f) fs.techProgress = Mathf.Max(0f, fs.techProgress - 0.35f);
            else if (fs.techBonus > 0)
            {
                fs.poorYears = 0;
                LoseAge(comp, fs, "LW_Decay_Poverty".Translate().Resolve());
            }
        }

        /// <summary>The towns the faction has at this moment. Its own list is the morning's: a town taken since then is not in it, a lost one still is.</summary>
        private static List<CompSettlementLife> TownsNow(FactionState fs)
        {
            if (Tuning.Inert) return fs.settlements;
            var towns = new List<CompSettlementLife>();
            foreach (Settlement st in Find.WorldObjects.Settlements)
                if (st.Faction == fs.faction && st.GetComponent<CompSettlementLife>() is { Active: true } s) towns.Add(s);
            return towns;
        }

        /// <summary>The faction loses one learned age (never below its kind's), and what it had learned toward the next.</summary>
        private static void LoseAge(LivingWorldComponent comp, FactionState fs, string cause)
        {
            fs.techBonus = Mathf.Max(0, fs.techBonus - 1);
            fs.techProgress = 0f;
            foreach (CompSettlementLife s in TownsNow(fs)) SettlementEconomy.RecomputeProfile(s);
            DeepTotals.NoteLoss(fs.factionId);
            Faction f = fs.faction;
            ChronicleEventDef def = LWChronicleDefOf.LW_TechLost;
            comp.chronicle.Record(def, def.text.Formatted(f.Name.Named("FACTION"), Effective(f).ToStringHuman().Named("AGE"), cause.Named("CAUSE")).Resolve(), f, silent: true);
        }

        /// <summary>A collapse: an age lost (if it had learned any), a dark age of <c>darkAgeMinYears..darkAgeMaxYears</c>, a chronicle entry and two legends.</summary>
        internal static void Collapse(LivingWorldComponent comp, FactionState fs, string detail)
        {
            LivingWorldTuningDef t = Tuning.T;
            Faction f = fs.faction;
            int years = Rand.RangeInclusive(t.darkAgeMinYears, Mathf.Max(t.darkAgeMinYears, t.darkAgeMaxYears));
            fs.darkAgeUntilTick = SimClock.Now + years * GenDate.TicksPerYear;
            fs.townsAtWindowStart = fs.settlements.Count;
            fs.windowStartTick = SimClock.Now;
            fs.capitalFellTick = FactionState.Never;
            DeepTotals.Collapses++;
            string cause = detail.StartsWith("towns:") ? "LW_Collapse_Towns".Translate(detail.Substring(6)).Resolve() : "LW_Collapse_Capital".Translate().Resolve();
            ChronicleEventDef def = LWChronicleDefOf.LW_FactionCollapsed;
            comp.chronicle.Record(def, def.text.Formatted(f.Name.Named("FACTION"), cause.Named("CAUSE")).Resolve(), f, silent: true);
            LegendRecord collapse = LegendRecords.Add(comp, LegendKind.Collapse, f, detail: detail);
            LegendRecords.Add(comp, LegendKind.DarkAge, f, detail: "years:" + years, causeId: collapse?.id ?? -1);
            if (fs.techBonus > 0) LoseAge(comp, fs, cause);
            else fs.techProgress = 0f;
        }

        private static int lastEraYear = int.MinValue;

        /// <summary>
        /// Once a year: the world's age (population-weighted mean effective tech level), banded with hysteresis; a 20-year
        /// drop of <c>eraDarkDrop</c> is a world dark age, a rich peaceful world a golden one. Each change is an era legend.
        /// </summary>
        private static void EraStep(LivingWorldComponent comp)
        {
            int year = LegendRecords.YearNow();
            if (year == lastEraYear) return;
            lastEraYear = year;
            float weighted = 0f, people = 0f;
            int living = 0;
            foreach (FactionState fs in comp.livingStates)
            {
                if (fs.faction == null || fs.faction.defeated || fs.settlements.Count == 0 || fs.faction.def.permanentEnemy) continue;
                living++;
                people += fs.population;
                weighted += fs.population * (int)Effective(fs.faction);
            }
            if (living == 0 || people <= 0f) return;
            float scalar = weighted / people;
            int band = Mathf.FloorToInt(scalar + 0.0001f);
            if (comp.eraBand < 0 || comp.eraSinceYear == int.MinValue)
            {
                comp.eraBand = band;
                comp.eraSinceYear = year;
                comp.eraReference = scalar;
                comp.eraReferenceYear = year;
                return;
            }
            LivingWorldTuningDef t = Tuning.T;
            string kind = null;
            bool settled = year - comp.eraSinceYear >= t.eraHysteresisYears;
            if (settled && (band > comp.eraBand ? scalar >= comp.eraBand + 1.15f : band < comp.eraBand && scalar < comp.eraBand - 0.15f))
            {
                kind = "shift";
                comp.eraBand = band;
            }
            else if (year - comp.eraReferenceYear >= 20)
            {
                if (settled && comp.eraReference - scalar >= t.eraDarkDrop) kind = "dark";
                else if (settled && MeanProsperity(comp) >= 0.55f && WarShare(comp, living) <= 0.15f) kind = "golden";
                comp.eraReference = scalar;
                comp.eraReferenceYear = year;
            }
            if (kind == null) return;
            comp.eraSinceYear = year;
            DeepTotals.EraChanges++;
            string age = ((TechLevel)Mathf.Clamp(band, 0, (int)TechLevel.Archotech)).ToStringHuman();
            string era = (kind == "dark" ? "LW_Era_Dark" : kind == "golden" ? "LW_Era_Golden" : "LW_Era_Shift").Translate().Resolve();
            ChronicleEventDef def = LWChronicleDefOf.LW_EraChanged;
            comp.chronicle.Record(def, def.text.Formatted(era.Named("ERA"), age.Named("AGE")).Resolve(), silent: true);
            LegendRecords.Add(comp, LegendKind.Era, detail: kind, nameA: age);
        }

        private static float MeanProsperity(LivingWorldComponent comp)
        {
            float sum = 0f;
            foreach (CompSettlementLife s in comp.activeSettlements) sum += s.prosperity;
            return comp.activeSettlements.Count == 0 ? 0f : sum / comp.activeSettlements.Count;
        }

        private static float WarShare(LivingWorldComponent comp, int living)
        {
            int wars = 0;
            foreach (War w in comp.wars)
                if (w.Active) wars++;
            return wars / (float)Mathf.Max(1, living);
        }

        /// <summary>A town of a more advanced faction was taken: its craftsmen teach the conquerors.</summary>
        public static void Notify_Captured(LivingWorldComponent comp, Faction conqueror, Faction loser)
        {
            FactionState fs = comp?.StateFor(conqueror);
            if (!Learning || fs == null || loser == null || !CanLearn(fs) || Effective(loser) <= Effective(conqueror)) return;
            fs.techProgress += 0.2f;
            if (fs.techProgress >= 1f) Advance(comp, fs);
        }

        private static void Advance(LivingWorldComponent comp, FactionState fs)
        {
            fs.techBonus++;
            DeepTotals.NoteGain(fs.factionId);
            fs.techProgress = 0f;
            foreach (CompSettlementLife s in TownsNow(fs)) SettlementEconomy.RecomputeProfile(s);
            Faction f = fs.faction;
            ChronicleEventDef def = LWChronicleDefOf.LW_KnowHowGained;
            comp.chronicle.Record(def, def.text.Formatted(f.Name.Named("FACTION"), Effective(f).ToStringHuman().Named("TECH"),
                f.def.techLevel.ToStringHuman().Named("OLD")).Resolve(), f);
            // Advance can run inside loops over the faction states (daily step, battles): the split happens after them.
            comp.pendingSplits ??= new();
            if (!comp.pendingSplits.Contains(fs.factionId)) comp.pendingSplits.Add(fs.factionId);
        }

        /// <summary>After the day's loops: factions that entered a new age this day may split (old ways).</summary>
        public static void ProcessSplits(LivingWorldComponent comp)
        {
            if (comp?.pendingSplits is not { Count: > 0 } pending) return;
            var ids = pending.ToArray();
            pending.Clear(); // a capture during a split may queue another advance for tomorrow
            foreach (int id in ids)
                if (comp.FactionById(id) is { defeated: false } parent && comp.ExistingStateFor(parent) is FactionState fs)
                    KeepTheOldWays(comp, fs);
        }

        /// <summary>
        /// The settings window's reset: every faction back to its kind's age, every town's profile recomputed (a town above
        /// what the lower tech carries comes down at once, one step). Old-ways splits and new peoples stay.
        /// </summary>
        public static (int factions, int towns) ResetAll(LivingWorldComponent comp)
        {
            comp.pendingSplits?.Clear();
            int factions = 0, towns = 0;
            foreach (FactionState fs in comp.factionStates)
            {
                TechLevel was = Effective(fs.faction);
                fs.techBonus = 0;
                fs.techProgress = 0f;
                // Only a faction whose effective level falls loses capacity and output (World Tech Level's cap can hold it at its kind's level anyway).
                bool lowered = Effective(fs.faction) < was;
                if (lowered) factions++;
                foreach (CompSettlementLife s in TownsNow(fs))
                {
                    SettlementEconomy.RecomputeProfile(s);
                    if (!lowered || !s.initialized) continue;
                    // The size at which the town feeds itself under its new tech, never above what the land carries.
                    float fed = s.populationCapacity * SettlementEconomy.FoodEquilibrium(s);
                    if (s.population <= fed) continue;
                    s.population = Mathf.Max(Tuning.T.minPopulation, Mathf.Min(s.population, fed));
                    towns++;
                }
            }
            MessageLines.Send("LW_KnowHow_ResetDone".Translate(factions, towns), MessageTypeDefOf.TaskCompletion, historical: false);
            return (factions, towns);
        }

        public static void ResetStatics()
        {
            TestForceSplit = false;
            lastEraYear = int.MinValue;
        }

        /// <summary>Tests: the pending old-ways splits, to put back after a case that advances factions.</summary>
        internal static List<int> TestPendingSplits
        {
            get => LivingWorldComponent.Instance?.pendingSplits?.ToList() ?? new();
            set => LivingWorldComponent.Instance.pendingSplits = value?.ToList() ?? new();
        }

        /// <summary>Tests: the next advance always splits off the old ways.</summary>
        public static bool TestForceSplit;

        /// <summary>Tests: advance a faction now (as if its know-how had filled up).</summary>
        public static void TestAdvance(LivingWorldComponent comp, FactionState fs) => Advance(comp, fs);

        /// <summary>
        /// Not everyone follows: when a big faction enters a new age, its most traditional town (poor, far from the
        /// capital) may break away as a faction of the old kind, at war with the reformers.
        /// </summary>
        private static void KeepTheOldWays(LivingWorldComponent comp, FactionState fs)
        {
            Faction f = fs.faction;
            if (!LivingWorldMod.Settings.allowConquest || Rebellion.OwnedTownCount(fs) < 5 || !Rebellion.CanSplit(f.def) || !Rebellion.CanRise(comp) || !(TestForceSplit || Rand.Chance(0.5f))) return;
            Settlement capital = SettlementOps.CapitalOf(f);
            CompSettlementLife pick = null;
            float best = float.MinValue;
            foreach (CompSettlementLife s in fs.settlements)
            {
                if (!Rebellion.OwnedTown(s, f) || s.Settlement == capital || SettlementOps.Protected(s.Settlement) || !SettlementOps.CanFall(s.Settlement)) continue;
                float far = capital == null ? 0f : Find.WorldGrid.ApproxDistanceInTiles(capital.Tile, s.Settlement.Tile);
                float score = far - 30f * s.prosperity;
                if (score > best)
                {
                    best = score;
                    pick = s;
                }
            }
            if (pick != null) Rebellion.Secede(comp, pick, f, "LW_WarCause_OldWays".Translate().Resolve());
        }

        /// <summary>"Neolithic" or "Neolithic → Medieval" (+ progress toward the next age).</summary>
        public static string Label(FactionState fs)
        {
            Faction f = fs.faction;
            TechLevel baseTech = f.def.techLevel, effective = Effective(f, fs.techBonus);
            string s = baseTech.ToStringHuman().CapitalizeFirst();
            if ((WtlCompat.Active ? (int)effective - (int)baseTech : fs.techBonus) > 0) s += " → " + effective.ToStringHuman();
            if (CanLearn(fs) && fs.techProgress >= 0.05f)
                s += " " + "LW_KnowHow_Learning".Translate(((TechLevel)((int)effective + 1)).ToStringHuman(), fs.techProgress.ToStringPercent()).Resolve();
            return s;
        }

        /// <summary>Strength factor in battle from know-how above the faction's kind.</summary>
        public static float BattleFactor(Faction f) => 1f + 0.15f * EffectiveBonus(f);

        /// <summary>The faction can still learn an age (a colonist may teach it: Story/Abroad.cs).</summary>
        internal static bool Teachable(FactionState fs) => fs != null && Learning && CanLearn(fs);

        /// <summary>A colonist taught the faction: its progress toward the next age rises by <paramref name="amount"/> (an age at 1). Returns what was added (0 when it cannot learn).</summary>
        internal static float Teach(LivingWorldComponent comp, FactionState fs, float amount)
        {
            if (fs == null || !Learning || !CanLearn(fs) || amount <= 0f) return 0f;
            fs.techProgress += amount;
            if (fs.techProgress >= 1f) Advance(comp, fs);
            return amount;
        }
    }

    /// <summary>
    /// Raiders of a faction that has learned beyond its kind bring better weapons: when the raid's lord is made, some
    /// raiders swap for a weapon of the faction's effective age (ranged for ranged, melee for melee).
    /// </summary>
    public static class RaidGear
    {
        private static readonly Dictionary<(TechLevel, bool), List<ThingDef>> candidates = new Dictionary<(TechLevel, bool), List<ThingDef>>();
        public static int StatUpgrades;

        private static HashSet<string> commonTags;

        /// <summary>Weapon tags carried by the pawns of ordinary visible factions (not cults, entities, special crews).</summary>
        private static HashSet<string> CommonTags()
        {
            if (commonTags != null) return commonTags;
            commonTags = new HashSet<string>();
            foreach (FactionDef fd in DefDatabase<FactionDef>.AllDefsListForReading)
            {
                if (!fd.humanlikeFaction || fd.hidden || fd.isPlayer || fd.pawnGroupMakers == null) continue;
                foreach (PawnGroupMaker maker in fd.pawnGroupMakers)
                    foreach (PawnGenOption o in maker.options ?? new List<PawnGenOption>())
                        if (o.kind?.weaponTags != null) commonTags.UnionWith(o.kind.weaponTags);
            }
            return commonTags;
        }

        private static List<ThingDef> Candidates(TechLevel tech, bool ranged)
        {
            if (candidates.TryGetValue((tech, ranged), out List<ThingDef> list)) return list;
            list = new List<ThingDef>();
            HashSet<string> common = CommonTags();
            foreach (ThingDef d in DefDatabase<ThingDef>.AllDefsListForReading)
                if (d.IsWeapon && d.techLevel == tech && d.equipmentType == EquipmentType.Primary && !d.weaponTags.NullOrEmpty()
                    && d.IsRangedWeapon == ranged && d.tradeability != Tradeability.None && !d.destroyOnDrop && d.BaseMarketValue < 2500f
                    && !d.defName.EndsWith("_Unique") && (d.comps == null || !d.comps.Any(c => c.compClass?.Name == "CompUniqueWeapon")) // no named unique weapons
                    && d.weaponTags.Any(common.Contains) // gear ordinary factions carry
                    && (d.Verbs == null || !d.Verbs.Any(v => v.verbClass?.Name == "Verb_ShootOneUse" || CeCompat.OneUseVerb(v.verbClass)))) // no single-use launchers
                    list.Add(d);
            candidates[(tech, ranged)] = list;
            return list;
        }

        /// <summary>The chance that a raider carries a weapon of what their people know instead of what their kind brings. The raid's points do not pay for it,
        /// and after 30 years of history old peoples are two ages up on landing day: a small raid comes as it is, and so does every raid with danger "as vanilla".</summary>
        internal static float Odds(int fighters, int agesUp) => fighters < 5 || !LivingWorldMod.Settings.AddsDanger ? 0f : 0.15f * agesUp;

        public static void Notify_RaidLordMade(Verse.AI.Group.Lord lord)
        {
            FactionState fs = LivingWorldComponent.Instance?.StateFor(lord.faction);
            int bonus = KnowHow.EffectiveBonus(lord.faction);
            if (fs == null || bonus <= 0) return;
            TechLevel tech = KnowHow.Effective(lord.faction);
            int upgraded = 0;
            float odds = Odds(lord.ownedPawns.Count(p => p.RaceProps.Humanlike), bonus);
            if (odds <= 0f) return;
            foreach (Pawn p in lord.ownedPawns)
                if (p.RaceProps.Humanlike && Rand.Chance(odds) && Upgrade(p, tech)) upgraded++;
            if (upgraded > 0 && Testing.AutoTest.Active) LWLog.Message($"[raid gear] {lord.faction.Name}: {upgraded} raiders carry {tech.ToStringHuman()} weapons");
        }

        /// <summary>Swaps the pawn's weapon for one of the given age; true if it changed.</summary>
        public static bool Upgrade(Pawn p, TechLevel tech)
        {
            // Combat Extended active but its ammo members gone: a gun swapped in would be empty.
            if (CeCompat.Expected && !CeCompat.AmmoReady) return false;
            ThingWithComps old = p.equipment?.Primary;
            if (old == null || old.def.techLevel >= tech) return false;
            // The most advanced age that has such weapons, at or below what they know (vanilla has no ultra guns).
            List<ThingDef> list = null;
            // Within reason: at most five times the old weapon's worth (a rifle becomes a charge rifle, not a doomsday launcher).
            float cap = Mathf.Max(200f, old.def.BaseMarketValue * 5f);
            for (TechLevel t = tech; t > old.def.techLevel && (list == null || list.Count == 0); t--) list = Candidates(t, old.def.IsRangedWeapon).Where(d => d.BaseMarketValue <= cap && HarCompat.CanEquip(d, p.def) && WtlCompat.Allows(d, p.Faction)).ToList();
            if (list == null || list.Count == 0 || !list.TryRandomElementByWeight(d => 1f / (1f + d.BaseMarketValue / 200f), out ThingDef def)) return false;
            ThingDef stuff = def.MadeFromStuff ? GenStuff.DefaultStuffFor(def) : null;
            var weapon = (ThingWithComps)ThingMaker.MakeThing(def, stuff);
            // Combat Extended loads a gun only in its own generation; a gun it cannot load never replaces the old one.
            if (!CeCompat.PrepareWeapon(p, weapon))
            {
                weapon.Destroy();
                return false;
            }
            p.equipment.DestroyEquipment(old);
            p.equipment.AddEquipment(weapon);
            CeCompat.AfterWeaponSwap(p, weapon);
            StatUpgrades++;
            return true;
        }
    }
}
