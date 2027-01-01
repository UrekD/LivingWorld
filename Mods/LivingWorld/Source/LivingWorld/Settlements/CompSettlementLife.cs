using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// The living state of an NPC settlement: people, wealth, defenders, goods. Attached in code to every
    /// Settlement-class world object def (see <see cref="SettlementCompInjector"/>); authoritative for its settlement.
    /// Seeded once after load/creation (initialized flag), stepped daily by <see cref="SettlementEconomy"/>.
    /// </summary>
    /// <summary>What limits a settlement's population right now.</summary>
    public enum GrowthState : byte { Unknown, Growing, FedSize, Crowded, Poor, Famine }

    public class CompSettlementLife : WorldObjectComp
    {
        public const int Schema = 1;
        /// <summary>The least <see cref="Scar"/> that shows: in the inspect line, the history log and what town maps change.</summary>
        public const float ScarVisible = 0.05f;

        public bool initialized;
        public int schemaVersion;
        public float population;
        /// <summary>0..1: wealth and well-being.</summary>
        public float prosperity = 0.5f;
        /// <summary>Defender strength in raid points.</summary>
        public float garrison;
        /// <summary>0..1: discontent (famine, war losses, occupation).</summary>
        public float unrest;
        /// <summary>Goods by commodity index, in value units.</summary>
        public float[] stock = new float[0];
        /// <summary>Recent imports per day (decaying), part of supply in prices.</summary>
        public float[] importsDaily;
        /// <summary>What the colony bought beyond the stores, by commodity index: goods brought back pay this off first. Null: nothing.</summary>
        internal float[] overdrawn;
        internal int overdrawnTick = FactionState.Never;
        /// <summary>What the town actually produced yesterday (after crowding and efficiency).</summary>
        public float[] producedDaily;
        public int foundedTicks = -1;
        public int famineDays;
        /// <summary>Share of food needs that went unmet yesterday (0..1).</summary>
        public float hunger;
        internal int grey, greySince, foodBanUntil;
        internal bool foodBanAllowsPurchases; // Absent in older saves, where both directions were banned.
        internal long greyUntil;
        internal int greyDead, gateSince = int.MaxValue;
        internal bool greyKnown;
        internal bool greyNotified;
        internal int greyRevealed;
        internal List<int> greySigns;
        internal SickKind sickKind;
        internal int sickSince;
        internal float sickToll, sickDead, sickShare, sickPopulation;
        internal SickNotice sickTold;
        internal float sickAid, sickSaved, sickCare;
        internal int patientsSent, lastPatient;
        internal int waitingOwner = -1;
        internal float waitingStrength, waitingSilver, waitingTrade;
        public bool famineAnnounced;
        /// <summary>
        /// Quiet recoveries from famine: absolute sim ticks of the first zero of real famine announcements, the four newest,
        /// unique and ascending. Recorded only for a standing active town in play; the announcement is consumed on the first zero, so a
        /// repeated zero, a loading, a seeding, a razing and a sale record nothing. Missing in old saves (coalesced on load).
        /// </summary>
        internal List<int> recoveryTicks = new List<int>();
        /// <summary>-1..1: the colony's reputation here, from how its people were treated as guests.</summary>
        public float fame;
        /// <summary>Faction that founded or first held the town (loadID); differs from the owner while occupied.</summary>
        public int originalFactionId = -1;
        public int occupiedSinceTicks = -1;
        /// <summary>Until when the colony's silver backs a rising of this occupied town, in sim time (<see cref="Rising"/>); -1 when none.</summary>
        public int risingUntil = -1;
        /// <summary>The pollution of the town's land when its people came to know it (<see cref="Pollution"/>); -1 until the first day.</summary>
        public float knownPollution = -1f;
        /// <summary>Recent trade volume (decays daily), drives prosperity.</summary>
        public float recentTrade;
        public int fairUntilTicks = -1;
        /// <summary>Sim time of the last fair and of the last "fair coming" notice to the colony.</summary>
        public int lastFairTicks = FactionState.Never, fairNoticeTicks = FactionState.Never;
        /// <summary>What the town last heard about its people held by the colony or sent away by it, and when (Prisoners, Leavers).</summary>
        public CaptiveNews captiveNews;
        public int captiveNewsTick = FactionState.Never;
        /// <summary>The chronicle entry of the last good deed its people thanked the colony for in person (<see cref="VisitorStories.Thank"/>).</summary>
        public int lw_thankedDeed = -1;
        /// <summary>Last fight against the town, won or lost, in sim time; Never in old saves and before the first fight.</summary>
        public int lastFightTicks = FactionState.Never;
        /// <summary>The start of the last threat to the town by animals, insects or mechanoids, in game ticks (<see cref="TownThreats"/>); -1 before the first.</summary>
        public int lastThreatTicks = -1;
        /// <summary>The last attack the town lost, in sim time (<see cref="SimClock.Now"/>), and how hard it was (0..1); town maps show it as a scar that fades.</summary>
        public int sackedTicks = FactionState.Never;
        public float sackSeverity;
        /// <summary>
        /// What the town's map was generated with (Settlements/TownMaps.cs, aftermath): the garrison and the count of defenders then, and the owner's faction
        /// id. -1 / 0 / -1 when no map holds a record; set at generation, spent (back to -1) when the map is removed.
        /// </summary>
        public float mapGarrison = -1f;
        public int mapDefenders;
        public int mapFactionId = -1;
        /// <summary>Arms the colony sold to this town's faction that still help its defence (silver of counted value), and that faction's load id (<see cref="ArmsTrade"/>).</summary>
        public float armsSupplied;
        public int armsFactionId = -1;
        /// <summary>How many of the town's people are hooked on drugs the colony sold (<see cref="DrugTrade"/>).</summary>
        public float hooked;
        // The day's deals share a starting count, exposure and cures, even across a reload.
        internal float drugOpening, drugCured;
        internal double drugExposure;
        /// <summary>What the colony was last told of it. From the epidemic letter until it is over the town trades no hard drugs with the colony.</summary>
        public DrugStage hookedTold;
        /// <summary>The chemical (ChemicalDef name) that hooked most of them, null without addicts. A plain string: it survives the loss of the mod that made the drug.</summary>
        public string hookedOn;
        /// <summary>
        /// The town's faiths (Ideology, <see cref="Faiths"/>): ideo load ids and their shares (summing to 1), null until the town's first faith step and
        /// while the part is inert. Keys are plain strings: they survive the loss of the ideo, and of the DLC.
        /// </summary>
        public List<string> faithKeys;
        public List<float> faithShares;
        /// <summary>The foreign faith last announced as this town's majority (chronicled once).</summary>
        public string faithMajority;
        /// <summary>Faith the town took in through trade since its last faith step (capped per step).</summary>
        public float faithTradeUsed;
        /// <summary>
        /// The town's peoples (Biotech, <see cref="Peoples"/>): xenotype defNames and their shares (summing to 1), null until the town's first peoples step
        /// and while the part is inert. Keys are plain strings: they survive the loss of the xenotype, and of the DLC.
        /// </summary>
        public List<string> xenoKeys;
        public List<float> xenoShares;
        /// <summary>Trade weight the town took in since its last peoples step (capped per step).</summary>
        public float xenoTradeUsed;

        /// <summary>The town's yearly fair falls in one of its six best growing twelfths (the warm half year), fixed per town.</summary>
        public Twelfth FairTwelfth => fairTwelfth ??= ComputeFairTwelfth();
        [Unsaved] private Twelfth? fairTwelfth;

        private Twelfth ComputeFairTwelfth()
        {
            int pick = (parent.ID & 0x7fffffff) % 6;
            if (seasonRatio == null) return (Twelfth)((parent.ID & 0x7fffffff) % 12);
            var order = new List<int> { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11 };
            order.SortByDescending(q => seasonRatio[q] * 100f - q * 0.01f);
            return (Twelfth)order[pick];
        }

        /// <summary>The growing season changed (profile recomputed): the fair date follows it.</summary>
        public void Notify_ProfileChanged() => fairTwelfth = null;

        /// <summary>Big and prosperous enough to hold its yearly fair.</summary>
        public bool HoldsFairs => Active && !Sickness.Shut(this) && Tier.order >= 2 && prosperity > 0.5f;
        /// <summary>Growing conditions per twelfth relative to the yearly mean (clamped 0.25..2), and the mean of those.</summary>
        [Unsaved] public float[] seasonRatio;
        [Unsaved] public float seasonRatioMean = 1f;
        /// <summary>Yearly mean of the raw growing conditions (0..1): low in cold places.</summary>
        [Unsaved] public float growingMean = 1f;
        /// <summary>Why the population moves the way it does (set daily, shown on the settlement tab).</summary>
        [Unsaved] public GrowthState growthState;

        /// <summary>Output factor of a seasonal commodity now: above 1 at harvest, below in winter; the yearly mean is exactly 1.</summary>
        public float SeasonFactor(CommodityDef c, Twelfth now)
        {
            if (c.seasonality <= 0f || seasonRatio == null) return 1f;
            return Mathf.Max(0f, 1f + c.seasonality * (seasonRatio[(int)now] - 1f)) / Mathf.Max(0.1f, 1f + c.seasonality * (seasonRatioMean - 1f));
        }

        public Twelfth TwelfthNow => GenDate.Twelfth(SimClock.TicksAbs, Find.WorldGrid.LongLatOf(parent.Tile).x);

        /// <summary>A great fair is on: traders from all around, better prices for visitors.</summary>
        public bool FairOn => fairUntilTicks > Find.TickManager.TicksGame && !Sickness.Shut(this);

        // Derived (not saved): recomputed from tile and faction.
        [Unsaved] public float[] productionPerCapita;
        [Unsaved] public float[] consumptionPerCapita;
        [Unsaved] public CommodityDef specialty;
        [Unsaved] public float populationCapacity;
        [Unsaved] private SettlementTierDef tierCache;

        public Settlement Settlement => (Settlement)parent;
        internal SettlementTradeMemory LastTrade;

        /// <summary>Takes part in the simulation: initialized, on the surface, owned by a simulated faction.</summary>
        public bool Active => initialized && parent?.Spawned == true && IsSimulatable(Settlement);
        internal bool HasEconomyProfile => productionPerCapita != null && consumptionPerCapita != null;

        internal bool CanOpenTownDiplomacy =>
            UnityData.IsInMainThread && Current.ProgramState == ProgramState.Playing && !SimClock.InHistory
            && LivingWorldStartup.SimulationReady && !LivingWorldMod.PreparingForRemoval
            && LivingWorldComponent.Instance is { historyDone: true, preparedForRemoval: false, CanAllocate: true } world
            && world.world != null && world.world == Find.World && Find.WorldObjects != null
            && LivingWorldMod.Settings is { simulateDiplomacy: true, worldParties: true }
            && parent is Settlement { ID: >= 0, Destroyed: false, Faction: { } owner }
            && owner is { def: { permanentEnemy: false }, loadID: >= 0, Hidden: false, temporary: false, defeated: false, HasGoodwill: true }
            && Active && world.ExistingStateFor(owner)?.faction == owner;

        public static bool IsSimulatable(Settlement s)
        {
            Faction f = s?.Faction;
            // Empire Refactored player colonies (Compat/EmpireCompat): another mod's settlement system, never LW's.
            return f?.def != null && !f.IsPlayer && !EmpireCompat.IsForeignManagedColony(s) && LivingWorldComponent.Instance?.CanAllocate == true && SettlementCompInjector.Ready(s.def)
                && Territory.LayerOf(s.Tile)?.IsRootSurface == true && FactionState.IsSimulated(f);
        }

        public SettlementTierDef Tier
        {
            get
            {
                if (tierCache == null || !TierFits(tierCache)) tierCache = TierFor(population);
                return tierCache;
            }
        }

        private bool TierFits(SettlementTierDef t)
        {
            SettlementTierDef next = null;
            foreach (SettlementTierDef d in DefDatabase<SettlementTierDef>.AllDefsListForReading)
                if (d.order == t.order + 1) next = d;
            return population >= t.minPopulation && (next == null || population < next.minPopulation);
        }

        public static SettlementTierDef TierFor(float pop)
        {
            SettlementTierDef best = null;
            foreach (SettlementTierDef d in DefDatabase<SettlementTierDef>.AllDefsListForReading)
                if (pop >= d.minPopulation && (best == null || d.order > best.order)) best = d;
            return best;
        }

        public float Stock(CommodityDef c) => c.index < stock.Length ? stock[c.index] : 0f;

        public float DailyConsumption(CommodityDef c) =>
            consumptionPerCapita == null || c.index >= consumptionPerCapita.Length ? 0f : consumptionPerCapita[c.index] * population + DrugTrade.Demand(this, c);

        /// <summary>Stores the town wants: a seasonal good's reserve grows with the length of its lean season.</summary>
        public float TargetStock(CommodityDef c) =>
            Mathf.Max(1f, DailyConsumption(c) * (c.targetStockDays + 30f * c.seasonality * Mathf.Clamp01(1f - growingMean)));

        public float DailySupply(CommodityDef c)
        {
            if (productionPerCapita == null || c.index >= productionPerCapita.Length) return 0f;
            float imports = importsDaily != null && c.index < importsDaily.Length ? importsDaily[c.index] : 0f;
            float produced = producedDaily != null && c.index < producedDaily.Length ? producedDaily[c.index] : productionPerCapita[c.index] * population;
            return produced + imports;
        }

        /// <summary>
        /// Price multiplier (above 1: short of it, pays more; below 1: plenty, sells cheap): the flow of supply against
        /// demand, adjusted by how full the stores are.
        /// </summary>
        public float PriceFactor(CommodityDef c) => PriceFactorAt(c, Stock(c));

        /// <summary><see cref="PriceFactor"/> as it would be with this much of the good in the stores.</summary>
        internal float PriceFactorAt(CommodityDef c, float stock)
        {
            float cons = DailyConsumption(c);
            if (cons <= 0f) return 1f;
            float flow = Mathf.Pow(cons / Mathf.Max(DailySupply(c), cons * 0.2f), c.elasticity);
            float target = TargetStock(c);
            float stores = Mathf.Pow(target / Mathf.Max(stock, target * 0.2f), c.elasticity * 0.3f);
            return Mathf.Clamp(flow * stores, Tuning.T.minPriceFactor, Tuning.T.maxPriceFactor);
        }

        public void AddImport(CommodityDef c, float amount)
        {
            if (importsDaily == null || importsDaily.Length != Commodities.Count) importsDaily = new float[Commodities.Count];
            importsDaily[c.index] += amount / 10f;
        }

        /// <summary>How much of the last lost attack still shows (0..1): the severity in full for <c>townScarFullDays</c>, then fading to nothing at <c>townScarFadeDays</c>. Derived, no RNG.</summary>
        public float Scar()
        {
            if (sackSeverity <= 0f || sackedTicks == FactionState.Never) return 0f;
            return sackSeverity * ScarFade(FactionState.Since(SimClock.Now, sackedTicks) / (float)GenDate.TicksPerDay, Tuning.T.townScarFullDays, Tuning.T.townScarFadeDays);
        }

        /// <summary>The share of a scar left after <paramref name="days"/>: 1 up to <paramref name="fullDays"/>, then linear down to 0 at <paramref name="fadeDays"/>.</summary>
        public static float ScarFade(float days, int fullDays, int fadeDays)
        {
            if (days <= fullDays) return 1f;
            if (fadeDays <= fullDays || days >= fadeDays) return 0f;
            return (fadeDays - days) / (fadeDays - fullDays);
        }

        /// <summary>An attack on the town was lost just now: a worse attack, or a scar still showing, is never made lighter.</summary>
        public void Notify_Sacked(float severity)
        {
            sackSeverity = Mathf.Clamp01(Mathf.Max(severity, Scar()));
            sackedTicks = SimClock.Now;
        }

        public bool Occupied => originalFactionId >= 0 && parent.Faction != null && parent.Faction.loadID != originalFactionId;

        /// <summary>The colony's deal moves the stores. A trader can sell more than the stores hold, so what comes back within a month counts only beyond that.</summary>
        internal void TradeStock(CommodityDef c, float units)
        {
            if (overdrawn != null && (overdrawn.Length != Commodities.Count || FactionState.Since(SimClock.Now, overdrawnTick) >= 30 * GenDate.TicksPerDay)) overdrawn = null;
            float left = Stock(c) + units;
            if (left < 0f)
            {
                (overdrawn ??= new float[Commodities.Count])[c.index] -= left;
                overdrawnTick = SimClock.Now;
            }
            else if (units > 0f && overdrawn != null)
            {
                float owed = Mathf.Min(units, overdrawn[c.index]);
                overdrawn[c.index] -= owed;
                left -= owed;
            }
            stock[c.index] = Mathf.Max(0f, left);
        }

        /// <summary>A copy to try days on: its own stores and flows, the same land and people (<see cref="Rising.DaysToRise"/>).</summary>
        internal CompSettlementLife Trial()
        {
            var copy = (CompSettlementLife)MemberwiseClone();
            copy.stock = (float[])stock.Clone();
            copy.importsDaily = (float[])importsDaily?.Clone();
            copy.producedDaily = (float[])producedDaily?.Clone();
            copy.overdrawn = (float[])overdrawn?.Clone();
            return copy;
        }

        /// <summary>Rows of ours the inspect pane shows without scrolling, beside the game's own, and the letters one of them holds.</summary>
        private const int InspectRows = 5, InspectRowLetters = 58;

        public override string CompInspectStringExtra()
        {
            if (!Active) return null;
            var lines = InspectLines();
            return string.Join("\n", lines.Take(InPane(lines)).Select(l => l.text));
        }

        /// <summary>What the inspect pane had no room for and the settlement tab does not tell elsewhere.</summary>
        internal List<string> InspectOverflow()
        {
            var lines = InspectLines();
            return lines.Skip(InPane(lines)).Where(l => !l.onTab).Select(l => l.text).ToList();
        }

        /// <summary>How many of the lines fit in the pane: in their order, up to the first that does not, since what matters most stands first.</summary>
        private int InPane(List<(string text, bool onTab)> lines)
        {
            // The game adds a row under ours for a seat that trades with the titled only, and for a day after a caravan left its map.
            int left = InspectRows - (Settlement.TraderKind?.TitleRequiredToTrade != null ? 1 : 0) - (Settlement.EnterCooldownBlocksEntering() ? 1 : 0), fit = 0;
            while (fit < lines.Count && (left -= 1 + lines[fit].text.StripTags().Length / InspectRowLetters) >= 0) fit++;
            return Mathf.Max(1, fit);
        }

        /// <summary>
        /// Everything the inspect text can tell, a row each: what is going on in the town first, then what it is like. onTab: the
        /// settlement tab has it in a place of its own.
        /// </summary>
        internal List<(string text, bool onTab)> InspectLines()
        {
            var lines = new List<(string, bool)>();
            void Add(string line, bool onTab = false)
            {
                if (line == null) return;
                foreach (string row in line.Split('\n')) lines.Add((row, onTab));
            }

            string kind = specialty == null ? "" : " · " + (specialty.specialtyLabel ?? specialty.label);
            Add("LW_Inspect_Settlement".Translate(Tier.LabelCap, Mathf.RoundToInt(population), ProsperityLabel(prosperity)) + kind, onTab: true);
            Add(ThreatNews.TownLine(this), onTab: true);
            if (Sickness.Shut(this)) Add((Sickness.Outbreak(this) ? "LW_Grey_Inspect" : "LW_Sick_Inspect").Translate(), onTab: true);
            else if (Sickness.Sick(this)) Add("LW_Sick_InspectOpen".Translate(), onTab: true);
            Add(Sides.InspectLine(Settlement));
            Add(Taken.TownLine(this));
            Add(Sieges.TownLine(this), onTab: true);
            if (famineDays > 0) Add(CountLabel.Of("LW_Inspect_Famine", famineDays));
            if (unrest >= 0.3f) Add("LW_Inspect_Restless".Translate(unrest.ToStringPercent()), onTab: true);
            if (Occupied && LivingWorldComponent.Instance.FactionById(originalFactionId) is Faction orig)
                Add("LW_Inspect_Occupied".Translate(orig.Name));
            Add(Tributaries.InspectLine(Settlement), onTab: Tributaries.HeldFor(Settlement) != null);
            Add(WarDead.TownLine(this));
            Add(Survivors.TownLine(this));
            Add(FriendsInside.InspectLine(this));
            Add(Commissions.TownLine(this));
            Add(PurchaseOrders.TownLine(this));
            Add(Pollution.InspectLine(this), onTab: true); // before the shortage it may be the cause of
            CommodityDef shortest = null;
            float worst = 1.3f;
            foreach (CommodityDef c in Commodities.All)
            {
                float f = PriceFactor(c);
                if (f > worst)
                {
                    worst = f;
                    shortest = c;
                }
            }
            AidRequest aid = AidRequests.ActiveFor(parent.ID);
            if (aid != null) Add("LW_Inspect_Aid".Translate(aid.commodity.label, Mathf.RoundToInt(aid.wanted - aid.delivered), (aid.deadlineTicks - Find.TickManager.TicksGame).ToStringTicksToPeriod()), onTab: true);
            else if (shortest != null) Add("LW_Inspect_ShortOf".Translate(shortest.label, worst.ToStringByStyle(ToStringStyle.FloatTwo)), onTab: true);
            if (FairOn) Add("LW_Inspect_Fair".Translate((fairUntilTicks - Find.TickManager.TicksGame).ToStringTicksToPeriod()));
            Add(TownMaps.DefendersLine(this));
            if (Scar() >= ScarVisible)
            {
                int scarDays = FactionState.SinceDays(SimClock.Now, sackedTicks);
                Add(scarDays == 0 ? "LW_Inspect_Scarred_Today".Translate().Resolve() : CountLabel.Of("LW_Inspect_Scarred", scarDays));
            }
            Add(Roads.InspectLine(Settlement), onTab: true);
            Add(Faiths.InspectLine(this), onTab: true);
            Add(Peoples.InspectLine(this), onTab: true);
            int territory = Territory.TileCount(parent);
            if (territory > 0) Add(CountLabel.Of("LW_Inspect_Territory", territory), onTab: true);
            if (Prefs.DevMode) Add($"[dev] garrison {garrison:F0} unrest {unrest:P0} trade {recentTrade:F0}");
            return lines;
        }

        public override IEnumerable<Gizmo> GetGizmos()
        {
            if (!SettlementCompInjector.Ready(parent?.def)) yield break;
            foreach (Gizmo g in Tributaries.Gizmos(Settlement)) yield return g;
            foreach (Gizmo g in HiredBands.Gizmos(this)) yield return g;
            foreach (Gizmo g in Abroad.Gizmos(this)) yield return g;
            if (CanOpenTownDiplomacy)
            {
                Game game = Current.Game;
                int revision = LivingWorldMod.RemovalRevision;
                yield return new Command_Action
                {
                    defaultLabel = "LW_TownDiplomacy_Gizmo".Translate(),
                    defaultDesc = "LW_TownDiplomacy_GizmoDesc".Translate(),
                    icon = LWIcons.Diplomacy,
                    groupKey = 0x4C575444, // LWTD
                    groupable = false,
                    action = () =>
                    {
                        if (game == Current.Game && revision == LivingWorldMod.RemovalRevision && CanOpenTownDiplomacy)
                            Find.WindowStack?.Add(new Dialog_Diplomacy(Settlement));
                    },
                };
            }
        }

        public override IEnumerable<Gizmo> GetCaravanGizmos(Caravan caravan)
        {
            foreach (Gizmo g in base.GetCaravanGizmos(caravan)) yield return g;
            if (!SettlementCompInjector.Ready(parent?.def)) yield break;
            foreach (Gizmo g in Commissions.CaravanGizmos(this, caravan)) yield return g;
            foreach (Gizmo g in WarDead.CaravanGizmos(this, caravan)) yield return g;
        }

        public override IEnumerable<FloatMenuOption> GetFloatMenuOptions(Caravan caravan)
        {
            foreach (FloatMenuOption o in base.GetFloatMenuOptions(caravan)) yield return o;
            if (!SettlementCompInjector.Ready(parent?.def)) yield break;
            foreach (FloatMenuOption o in WarDead.FloatMenuOptions(this, caravan)) yield return o;
        }

        public static string ProsperityLabel(float p) =>
            (p < 0.2f ? "LW_Prosperity_Destitute" : p < 0.4f ? "LW_Prosperity_Poor" : p < 0.6f ? "LW_Prosperity_Modest" : p < 0.8f ? "LW_Prosperity_Prosperous" : "LW_Prosperity_Thriving").Translate();

        public override void PostExposeData()
        {
            SettlementTradeMemory.Look(ref LastTrade);
            Scribe_Values.Look(ref initialized, "lw_initialized");
            Scribe_Values.Look(ref schemaVersion, "lw_schema");
            Scribe_Values.Look(ref population, "lw_population");
            Scribe_Values.Look(ref prosperity, "lw_prosperity", 0.5f);
            Scribe_Values.Look(ref garrison, "lw_garrison");
            Scribe_Values.Look(ref unrest, "lw_unrest");
            Scribe_Values.Look(ref foundedTicks, "lw_founded", -1);
            Scribe_Values.Look(ref famineDays, "lw_famineDays");
            Scribe_Values.Look(ref hunger, "lw_hunger");
            if (Scribe.mode != LoadSaveMode.Saving || grey > 0 && TaintedFood.On)
            {
                Scribe_Values.Look(ref grey, "lw_grey");
                Scribe_Values.Look(ref greySince, "lw_greySince");
                Scribe_Values.Look(ref greyKnown, "lw_greyKnown");
                Scribe_Values.Look(ref greyNotified, "lw_greyNotified");
                Scribe_Values.Look(ref greyRevealed, "lw_greyRevealed");
                if (Scribe.mode != LoadSaveMode.Saving || greySigns is { Count: > 0 })
                    Scribe_Collections.Look(ref greySigns, "lw_greySigns", LookMode.Value);
            }
            if (Scribe.mode != LoadSaveMode.Saving || GreyOutbreak.Banned(this))
            {
                Scribe_Values.Look(ref foodBanUntil, "lw_foodBanUntil");
                Scribe_Values.Look(ref foodBanAllowsPurchases, "lw_foodBanAllowsPurchases", false);
            }
            if (Scribe.mode != LoadSaveMode.Saving || Sickness.Sick(this) || Sickness.Outbreak(this))
            {
                Scribe_Values.Look(ref greyUntil, "lw_greyUntil");
                Scribe_Values.Look(ref greyDead, "lw_greyDead");
                Scribe_Values.Look(ref gateSince, "lw_gateSince", int.MaxValue);
                Scribe_Values.Look(ref sickKind, "lw_sickKind");
                Scribe_Values.Look(ref sickSince, "lw_sickSince");
                Scribe_Values.Look(ref sickToll, "lw_sickToll");
                Scribe_Values.Look(ref sickShare, "lw_sickShare");
                Scribe_Values.Look(ref sickPopulation, "lw_sickPopulation");
                Scribe_Values.Look(ref sickDead, "lw_sickDead");
                Scribe_Values.Look(ref sickTold, "lw_sickTold");
                Scribe_Values.Look(ref sickSaved, "lw_sickSaved");
                Scribe_Values.Look(ref sickAid, "lw_sickAid");
                Scribe_Values.Look(ref sickCare, "lw_sickCare");
                Scribe_Values.Look(ref patientsSent, "lw_patientsSent");
                Scribe_Values.Look(ref lastPatient, "lw_lastPatient");
                if (Scribe.mode == LoadSaveMode.PostLoadInit && sickKind == SickKind.GreyFlesh)
                {
                    // The first release candidate used the plague fields for a meal closure.
                    gateSince = sickSince;
                    greyUntil = sickSince + (long)Tuning.T.greyShutDays * GenDate.TicksPerDay;
                    greyDead = Mathf.RoundToInt(sickDead);
                    sickKind = SickKind.None;
                    sickSince = 0;
                    sickDead = 0f;
                    sickTold = SickNotice.None;
                }
            }
            Scribe_Values.Look(ref waitingOwner, "lw_waitingOwner", -1);
            Scribe_Values.Look(ref waitingStrength, "lw_waitingStrength");
            Scribe_Values.Look(ref waitingSilver, "lw_waitingSilver");
            Scribe_Values.Look(ref waitingTrade, "lw_waitingTrade");
            Scribe_Values.Look(ref famineAnnounced, "lw_famineAnnounced");
            // Recovery ticks: absent in old saves; coalesce and normalise on load (four newest unique, ascending).
            Scribe_Collections.Look(ref recoveryTicks, "lw_recoveryTicks", LookMode.Value);
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                recoveryTicks ??= new List<int>();
                // Against the loaded clock, before the cap - a tick the clock has not reached is not a fact yet and
                // would be shown at once and crowd a real recovery out of the four the list keeps.
                int now = SimClock.TicksAbs;
                recoveryTicks.RemoveAll(t => t <= 0 || t > now);
                recoveryTicks.Sort();
                for (int i = recoveryTicks.Count - 1; i > 0; i--)
                    if (recoveryTicks[i] == recoveryTicks[i - 1]) recoveryTicks.RemoveAt(i);
                while (recoveryTicks.Count > 4) recoveryTicks.RemoveAt(0);
            }
            Scribe_Values.Look(ref fame, "lw_fame");
            Scribe_Values.Look(ref originalFactionId, "lw_originalFaction", -1);
            Scribe_Values.Look(ref occupiedSinceTicks, "lw_occupiedSince", -1);
            Scribe_Values.Look(ref risingUntil, "lw_risingUntil", -1);
            Scribe_Values.Look(ref knownPollution, "lw_knownPollution", -1f);
            Scribe_Values.Look(ref recentTrade, "lw_recentTrade");
            Scribe_Values.Look(ref fairUntilTicks, "lw_fairUntil", -1);
            Scribe_Values.Look(ref lastFairTicks, "lw_lastFair", FactionState.Never);
            Scribe_Values.Look(ref fairNoticeTicks, "lw_fairNotice", FactionState.Never);
            Scribe_Values.Look(ref captiveNews, "lw_captiveNews");
            Scribe_Values.Look(ref captiveNewsTick, "lw_captiveNewsTick", FactionState.Never);
            Scribe_Values.Look(ref lw_thankedDeed, "lw_thankedDeed", -1);
            Scribe_Values.Look(ref lastFightTicks, "lw_lastFightTicks", FactionState.Never);
            Scribe_Values.Look(ref lastThreatTicks, "lw_lastThreatTicks", -1);
            Scribe_Values.Look(ref sackedTicks, "lw_sackedTicks", FactionState.Never);
            Scribe_Values.Look(ref sackSeverity, "lw_sackSeverity");
            Scribe_Values.Look(ref mapGarrison, "lw_mapGarrison", -1f);
            Scribe_Values.Look(ref mapDefenders, "lw_mapDefenders");
            Scribe_Values.Look(ref mapFactionId, "lw_mapFactionId", -1);
            Scribe_Values.Look(ref armsSupplied, "lw_arms");
            Scribe_Values.Look(ref armsFactionId, "lw_armsFaction", -1);
            Scribe_Values.Look(ref hooked, "lw_hooked");
            Scribe_Values.Look(ref drugOpening, "lw_drugOpening");
            Scribe_Values.Look(ref drugExposure, "lw_drugExposure");
            Scribe_Values.Look(ref drugCured, "lw_drugCured");
            Scribe_Values.Look(ref hookedTold, "lw_hookedTold");
            Scribe_Values.Look(ref hookedOn, "lw_hookedOn");
            // Stock and flows follow commodity names when defs change. Missing imports mean zero.
            CommodityScribe.Look(ref stock, "lw_stock");
            if (Scribe.mode != LoadSaveMode.Saving || importsDaily != null)
                CommodityScribe.Look(ref importsDaily, "lw_importsDaily");
            if (Scribe.mode != LoadSaveMode.Saving || overdrawn?.Any(u => u > 0f) == true)
            {
                CommodityScribe.Look(ref overdrawn, "lw_overdrawn");
                Scribe_Values.Look(ref overdrawnTick, "lw_overdrawnTick", FactionState.Never);
            }
            // An empty dictionary can also mean a measured zero yield. Only absent observations use baseline output.
            bool hasProduction = producedDaily != null;
            Scribe_Values.Look(ref hasProduction, "lw_hasProduction", false);
            if (hasProduction) CommodityScribe.Look(ref producedDaily, "lw_producedDaily");
            else if (Scribe.mode == LoadSaveMode.LoadingVars) producedDaily = null;
            // Faith mix: written only once the town has one, so a save of a world without Ideology (or with the part off) carries nothing new.
            if (Scribe.mode != LoadSaveMode.Saving || faithKeys != null)
            {
                Scribe_Collections.Look(ref faithKeys, "lw_faithKeys", LookMode.Value);
                Scribe_Collections.Look(ref faithShares, "lw_faithShares", LookMode.Value);
                Scribe_Values.Look(ref faithTradeUsed, "lw_faithTradeUsed");
            }
            Scribe_Values.Look(ref faithMajority, "lw_faithMajority");
            // Peoples: written only once the town has a mix, so a save of a world without Biotech (or with the part off) carries nothing new.
            if (Scribe.mode != LoadSaveMode.Saving || xenoKeys != null)
            {
                Scribe_Collections.Look(ref xenoKeys, "lw_xenoKeys", LookMode.Value);
                Scribe_Collections.Look(ref xenoShares, "lw_xenoShares", LookMode.Value);
                Scribe_Values.Look(ref xenoTradeUsed, "lw_xenoTradeUsed");
            }
            if (Scribe.mode == LoadSaveMode.PostLoadInit && xenoKeys != null && (xenoShares == null || xenoShares.Count != xenoKeys.Count || xenoKeys.Contains(null) || xenoShares.Exists(float.IsNaN)))
            {
                xenoKeys = null;
                xenoShares = null;
            }
            if (Scribe.mode == LoadSaveMode.PostLoadInit && faithKeys != null && (faithShares == null || faithShares.Count != faithKeys.Count || faithKeys.Contains(null)))
            {
                faithKeys = null;
                faithShares = null;
            }
        }
    }

    /// <summary>Adds <see cref="CompSettlementLife"/> to every Settlement-class world object def (incl. modded ones).</summary>
    public static class SettlementCompInjector
    {
        internal static readonly WorldCompSetup Setup = new(typeof(Settlement), typeof(CompSettlementLife), PrepareTabs);
        internal static bool Ready(WorldObjectDef def) => Setup.Ready(def) && LivingWorldStartup.SimulationReady;
        public static void Inject() => Setup.Inject(DefDatabase<WorldObjectDef>.AllDefsListForReading);

        private static bool PrepareTabs(WorldObjectDef def)
        {
            // Empire Refactored player colonies: no LW comp, inspect tab or gizmos on them at all (Compat/EmpireCompat).
            if (EmpireCompat.IsColonyWorldObjectDef(def)) return false;
            if (def.inspectorTabs?.Contains(null) == true || def.inspectorTabsResolved?.Contains(null) == true)
            {
                WorldCompSetup.Warn(def, "inspect tab entry is missing; skipped LW settlement setup");
                return false;
            }
            var type = typeof(WITab_SettlementLife);
            bool addResolved = def.inspectorTabsResolved?.Exists(t => t.GetType() == type) != true;
            if (addResolved)
            {
                var tab = InspectTabManager.GetSharedInstance(type);
                if (tab == null)
                {
                    WorldCompSetup.Warn(def, "LW settlement inspect tab could not be resolved");
                    return false;
                }
                (def.inspectorTabsResolved ??= new List<InspectTabBase>()).Add(tab);
            }
            if (def.inspectorTabs?.Contains(type) != true)
                (def.inspectorTabs ??= new List<System.Type>()).Add(type);
            return true;
        }
    }
}
