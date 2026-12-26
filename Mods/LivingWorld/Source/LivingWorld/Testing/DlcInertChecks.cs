using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>
    /// Registered for every plan: a DLC part is inert while its gate is off. Logs <c>dlc inert: ideology=absent|off|classic|on</c>; with the gate off, no
    /// state exists (outside the "load" plan, which loads data an earlier run kept), no patch of ours sits on the part's targets when the DLC is absent, the
    /// overlay mode is not offered, and forced calls into the part change nothing (the data and the chronicle are compared before and after).
    /// Later steps add their part's checks here.
    /// </summary>
    public static class DlcInertChecks
    {
        private const string Tag = "[LivingWorld:test] dlc inert: ";
        /// <summary>A key that resolves to no ideo: what an ungated minor step forgets from a faction's lists.</summary>
        private const string StaleKey = "Ideo_999999";

        public static void Register() => AutoTest.Checks.Add(Controlled);

        public static IEnumerable<string> Controlled()
        {
            var bad = new List<string>();
            LivingWorldComponent c = LivingWorldComponent.Instance;
            if (c == null || Environment.GetEnvironmentVariable("LIVINGWORLD_TEST_NOSIM") == "1") return bad;
            try
            {
                Ideology(bad, c);
            }
            catch (Exception e)
            {
                bad.Add($"dlc inert (ideology): {e.GetType().Name}: {e.Message}");
            }
            try
            {
                Biotech(bad, c);
            }
            catch (Exception e)
            {
                bad.Add($"dlc inert (biotech): {e.GetType().Name}: {e.Message}");
            }
            return bad;
        }

        /// <summary>A short account of the peoples state: every town's mix and trade weight (what a forced call must not change).</summary>
        private static string PeoplesFingerprint(LivingWorldComponent c)
        {
            var sb = new System.Text.StringBuilder();
            foreach (CompSettlementLife s in c.activeSettlements)
            {
                sb.Append(s.parent.ID).Append(':').Append(s.xenoTradeUsed.ToString("F6"));
                if (s.xenoKeys != null)
                    for (int i = 0; i < s.xenoKeys.Count; i++) sb.Append(s.xenoKeys[i]).Append('=').Append(s.xenoShares[i].ToString("F6")).Append(';');
                sb.Append('|');
            }
            return sb.ToString();
        }

        /// <summary>
        /// The peoples part (Biotech): the gate reads the state, the <c>Off</c> set switches it off, the generation patch exists exactly when Biotech does; with the
        /// part on, one generation in a test scope is rewritten (so the block cannot pass on a dead patch). With it off or absent no state exists, nothing is shown,
        /// the counters are 0 (read first), forced calls change nothing and a generation in a scope with a forced mix is left alone. The control (off, Biotech
        /// active, not prepared): with the setting switched on for the moment a forced step seeds towns, so the step would have been seen.
        /// </summary>
        private static void Biotech(List<string> bad, LivingWorldComponent c)
        {
            const string g = "dlc inert (biotech)";
            string state = !ModsConfig.BiotechActive ? "absent" : LivingWorldMod.Settings.xenotypes ? "on" : "off";
            Log.Message(Tag + $"biotech={state}");
            // The counters first, before any forced call below could move them.
            (int steps, int seeded) = (Peoples.StatTownSteps, Peoples.StatSeeded);
            if (Dlc.Xenotypes != (state == "on")) bad.Add($"{g}: the gate reads {Dlc.Xenotypes} with biotech {state}");
            LivingWorldSettings off = typeof(LivingWorldMod).GetField("Off", BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null) as LivingWorldSettings;
            if (off == null || off.xenotypes) bad.Add($"{g}: the settings of a save prepared for removal do not switch the peoples off");
            bool patched = Harmony.GetPatchInfo(AccessTools.Method(typeof(PawnGenerator), nameof(PawnGenerator.XenotypesAvailableFor)))
                ?.Postfixes.Any(p => p.owner == LivingWorldStartup.HarmonyId && p.PatchMethod.DeclaringType == typeof(Patch_PawnGenerator_XenotypesAvailableFor)) == true;
            if (patched != ModsConfig.BiotechActive) bad.Add($"{g}: the xenotype patch is {(patched ? "applied" : "not applied")} with biotech {state}");
            if (state == "on")
            {
                (bool made, bool rewritten) = XenoChecks.GenerationProbe(c);
                if (made && !rewritten) bad.Add($"{g}: the xenotype patch changes nothing in a scope with the part on");
                Log.Message(Tag + $"biotech=on: the generation probe {(made ? (rewritten ? "was rewritten" : "was NOT rewritten") : "had no town to use")}");
                return;
            }
            if (AutoTest.Plan != "load")
            {
                int withData = c.activeSettlements.Count(s => s.xenoKeys != null || s.xenoShares != null);
                if (withData > 0) bad.Add($"{g}: {withData} towns carry peoples with biotech {state}");
            }
            if (steps != 0 || seeded != 0) bad.Add($"{g}: a peoples counter moved with biotech {state} (steps {steps}, seeded {seeded})");
            CompSettlementLife a = c.activeSettlements.FirstOrDefault(), b = c.activeSettlements.Skip(1).FirstOrDefault();
            if (a != null)
            {
                // With a mix planted in the town (a save made with the part on keeps its mixes frozen): nothing is shown.
                (List<string> k, List<float> v) = (a.xenoKeys, a.xenoShares);
                try
                {
                    a.xenoKeys = new List<string> { "Baseliner" };
                    a.xenoShares = new List<float> { 1f };
                    if (Peoples.InspectLine(a) != null) bad.Add($"{g}: a town has a peoples line with biotech {state}");
                    if (Peoples.TabRows(a, out _, out _) != null) bad.Add($"{g}: a town has peoples rows with biotech {state}");
                    if (c.ExistingStateFor(a.Settlement.Faction) is FactionState fs && Peoples.FactionLine(fs) != null) bad.Add($"{g}: a faction has a peoples line with biotech {state}");
                }
                finally
                {
                    (a.xenoKeys, a.xenoShares) = (k, v);
                }
            }
            string before = PeoplesFingerprint(c);
            bool all = Peoples.TestStepAll;
            try
            {
                Peoples.TestStepAll = true;
                Peoples.DailyStep(c, 1f);
                if (a != null && b != null)
                {
                    Peoples.EnsureMix(a);
                    Peoples.Notify_Delivery(a.Settlement, b, 100f);
                    Peoples.Notify_Capturing(b);
                    Peoples.Notify_Conquered(b, a.Settlement.Faction);
                    Peoples.Notify_Founded(b, a);
                }
            }
            finally
            {
                Peoples.TestStepAll = all;
            }
            if (PeoplesFingerprint(c) != before) bad.Add($"{g}: a forced call into the peoples part changed the world with biotech {state}");
            if (Peoples.StatTownSteps != 0 || Peoples.StatSeeded != 0) bad.Add($"{g}: a forced call moved a peoples counter with biotech {state}");
            // One generation in a town's scope with a forced mix is left alone.
            (bool probed, bool changed) = XenoChecks.GenerationProbe(c, real: true);
            if (probed && changed) bad.Add($"{g}: a pawn made in a town's scope with a forced mix was given the town's people with biotech {state}");
            if (Patch_PawnGenerator_XenotypesAvailableFor.Applied != 0) bad.Add($"{g}: the xenotype patch rewrote {Patch_PawnGenerator_XenotypesAvailableFor.Applied} dictionaries with biotech {state}");
            Log.Message(Tag + $"biotech={state}: no peoples data, nothing shown, forced calls changed nothing");
            if (state == "off") PeoplesControl(bad, c, g);
        }

        /// <summary>The positive control of the forced peoples step: the setting is switched on for the moment and the step must seed towns.</summary>
        private static void PeoplesControl(List<string> bad, LivingWorldComponent c, string g)
        {
            LivingWorldSettings stored = LivingWorldMod.Stored;
            bool setting = stored.xenotypes, all = Peoples.TestStepAll;
            var comps = c.activeSettlements.Select(s => (s, k: s.xenoKeys, v: s.xenoShares, used: s.xenoTradeUsed)).ToList();
            var factions = c.factionStates.Select(fs => (fs, fs.xenoSeedKeys, fs.xenoSeedShares, fs.xenoSeedIdeo, fs.xenoKeys, fs.xenoShares, fs.xenoAggregateDay)).ToList();
            (int steps, int seeded, double tradeSum, int tradeSteps) = (Peoples.StatTownSteps, Peoples.StatSeeded, Peoples.StatTradeWeightSum, Peoples.StatTradeSteps);
            try
            {
                stored.xenotypes = true;
                if (!Dlc.Xenotypes)
                {
                    Log.Message(Tag + "biotech=off: the gate stays off with the setting switched (a save prepared for removal), the forced step has no control");
                    return;
                }
                Peoples.TestStepAll = true;
                Peoples.DailyStep(c, 1f);
                int made = c.activeSettlements.Count(s => s.xenoKeys != null);
                if (made == 0) bad.Add($"{g}: the control step with the gate on seeded no town, the forced step case cannot tell with biotech off");
                Log.Message(Tag + $"biotech=off: the control step with the gate on seeded {made} towns");
            }
            finally
            {
                stored.xenotypes = setting;
                Peoples.TestStepAll = all;
                foreach ((CompSettlementLife s, List<string> k, List<float> v, float used) in comps) (s.xenoKeys, s.xenoShares, s.xenoTradeUsed) = (k, v, used);
                foreach (var f in factions) (f.fs.xenoSeedKeys, f.fs.xenoSeedShares, f.fs.xenoSeedIdeo, f.fs.xenoKeys, f.fs.xenoShares, f.fs.xenoAggregateDay) = (f.xenoSeedKeys, f.xenoSeedShares, f.xenoSeedIdeo, f.xenoKeys, f.xenoShares, f.xenoAggregateDay);
                (Peoples.StatTownSteps, Peoples.StatSeeded, Peoples.StatTradeWeightSum, Peoples.StatTradeSteps) = (steps, seeded, tradeSum, tradeSteps);
            }
        }

        /// <summary>A short account of the faith state: every town's mix and majority, and the chronicle's length (what a forced call must not change).</summary>
        private static string FaithFingerprint(LivingWorldComponent c)
        {
            var sb = new System.Text.StringBuilder().Append(c.chronicle.Count).Append('|');
            foreach (CompSettlementLife s in c.activeSettlements)
            {
                sb.Append(s.parent.ID).Append(':').Append(s.faithMajority).Append(':').Append(s.faithTradeUsed.ToString("F6"));
                if (s.faithKeys != null)
                    for (int i = 0; i < s.faithKeys.Count; i++) sb.Append(s.faithKeys[i]).Append('=').Append(s.faithShares[i].ToString("F6")).Append(';');
                sb.Append('|');
            }
            return sb.ToString();
        }

        private static void Ideology(List<string> bad, LivingWorldComponent c)
        {
            const string g = "dlc inert (ideology)";
            bool classic = Find.IdeoManager != null && Find.IdeoManager.classicMode;
            string state = !ModsConfig.IdeologyActive ? "absent" : classic ? "classic" : LivingWorldMod.Settings.faiths ? "on" : "off";
            Log.Message(Tag + $"ideology={state}");
            if (Dlc.Faiths != (state == "on")) bad.Add($"{g}: the gate reads {Dlc.Faiths} with ideology {state}");
            if (Environment.GetEnvironmentVariable("LIVINGWORLD_IDEO_CLASSIC") == "1" && ModsConfig.IdeologyActive && !classic) bad.Add($"{g}: the run was to be in classic mode and is not");
            // The town faith patch exists exactly when Ideology does (its Prepare), whatever the setting says; its body is what the gate switches off.
            bool patched = Harmony.GetPatchInfo(AccessTools.Method(typeof(PawnGenerator), nameof(PawnGenerator.GeneratePawn), new[] { typeof(PawnGenerationRequest) }))
                ?.Prefixes.Any(p => p.owner == LivingWorldStartup.HarmonyId && p.PatchMethod.DeclaringType == typeof(Patch_PawnGenerator_TownFaith)) == true;
            if (patched != ModsConfig.IdeologyActive) bad.Add($"{g}: the town faith patch is {(patched ? "applied" : "not applied")} with ideology {state}");
            if (state == "on")
            {
                if (!WorldOverlay.IsImplemented(WorldOverlayMode.Faiths)) bad.Add($"{g}: the faiths overlay is not offered with the part on");
                return;
            }
            // The gate is off: nothing is offered, nothing exists, and a forced call does nothing.
            if (WorldOverlay.IsImplemented(WorldOverlayMode.Faiths) || WorldOverlay.ImplementedModes.Contains(WorldOverlayMode.Faiths)) bad.Add($"{g}: the faiths overlay is offered with ideology {state}");
            if (WorldOverlay.ModeLabel(WorldOverlayMode.Faiths) != WorldOverlay.ModeLabel(WorldOverlayMode.Off)) bad.Add($"{g}: the faiths overlay mode does not read as off with ideology {state}");
            if (AutoTest.Plan != "load")
            {
                int withData = c.activeSettlements.Count(s => s.faithKeys != null || s.faithShares != null || s.faithMajority != null);
                if (withData > 0) bad.Add($"{g}: {withData} towns carry faith data with ideology {state}");
                if (c.chronicle.entries.Any(e => e.def == LWChronicleDefOf.LW_FaithTookRoot)) bad.Add($"{g}: a faith took root with ideology {state}");
                if (c.factionStates.Any(fs => fs.faithKeys != null)) bad.Add($"{g}: a faction carries a faith mix with ideology {state}");
                if (c.factionStates.Any(fs => fs.addedMinors?.Count > 0 || fs.minorDropStreak?.Count > 0 || fs.colonyHeldMinors?.Count > 0)) bad.Add($"{g}: a faction carries minor faiths we added with ideology {state}");
                if (c.chronicle.entries.Any(e => e.def == LWChronicleDefOf.LW_FaithTolerated)) bad.Add($"{g}: a faith was tolerated with ideology {state}");
            }
            if (!ModsConfig.IdeologyActive)
            {
                // No patch of ours on the part's targets without the DLC (D2 and D3 add theirs behind Prepare).
                foreach (MethodBase target in Targets())
                {
                    Patches info = Harmony.GetPatchInfo(target);
                    if (info != null && info.Prefixes.Concat(info.Postfixes).Concat(info.Transpilers).Concat(info.Finalizers).Any(p => p.owner == LivingWorldStartup.HarmonyId && p.PatchMethod.DeclaringType != typeof(Patch_PawnGenerator_HistoryPeople))) // the same-seed hook serves every setup
                        bad.Add($"{g}: {target.DeclaringType?.Name}.{target.Name} is patched by us without Ideology");
                }
            }
            // Forced calls into the part (with the gate off) change nothing: the daily step for every town, a delivery, a conquest, a founding, the effects.
            string before = FaithFingerprint(c);
            bool all = Faiths.TestStepAll;
            try
            {
                Faiths.TestStepAll = true;
                Faiths.DailyStep(c, 1f);
                CompSettlementLife a = c.activeSettlements.FirstOrDefault(), b = c.activeSettlements.Skip(1).FirstOrDefault();
                if (a != null && b != null)
                {
                    Faiths.Notify_Delivery(a.Settlement, b, 100f);
                    Faiths.Notify_Capturing(b);
                    Faiths.Notify_Conquered(b, a.Settlement.Faction, holyWar: true);
                    Faiths.Notify_Founded(b, a);
                    Faiths.Notify_Uprising(b);
                    Faiths.Notify_Rebelled(b);
                    if (Faiths.UnrestTerm(a) != 0f) bad.Add($"{g}: the unrest term is {Faiths.UnrestTerm(a)} with ideology {state}");
                    if (Faiths.InspectLine(a) != null) bad.Add($"{g}: a town has a faith line with ideology {state}");
                    if (c.ExistingStateFor(a.Settlement.Faction) is FactionState fs && Faiths.FactionLine(fs) != null) bad.Add($"{g}: a faction has a faith line with ideology {state}");
                }
            }
            finally
            {
                Faiths.TestStepAll = all;
            }
            ForcedMinorsAndGeneration(bad, c, g, state);
            // The drift between two factions is the old fixed value: +0.2 for one primary ideoligion, −0.1 for two, nothing without ideoligions.
            List<FactionState> ruled = c.factionStates.Where(fs => fs.faction != null).ToList();
            List<FactionState> withIdeo = ruled.Where(fs => fs.faction.ideos?.PrimaryIdeo != null).ToList();
            if (withIdeo.Count > 0 && Diplomacy.FaithDrift(withIdeo[0], withIdeo[0]) != 0.2f) bad.Add($"{g}: two factions of one ideoligion drift {Diplomacy.FaithDrift(withIdeo[0], withIdeo[0])}, not the old +0.2 with ideology {state}");
            FactionState other = withIdeo.Skip(1).FirstOrDefault(fs => withIdeo.Count > 0 && fs.faction.ideos.PrimaryIdeo != withIdeo[0].faction.ideos.PrimaryIdeo);
            if (other != null && Diplomacy.FaithDrift(withIdeo[0], other) != -0.1f) bad.Add($"{g}: two factions of different ideoligions drift {Diplomacy.FaithDrift(withIdeo[0], other)}, not the old −0.1 with ideology {state}");
            if (withIdeo.Count == 0 && ruled.Count > 1 && Diplomacy.FaithDrift(ruled[0], ruled[1]) != 0f) bad.Add($"{g}: factions without ideoligions drift {Diplomacy.FaithDrift(ruled[0], ruled[1])} with ideology {state}");
            if (Faiths.StatTownSteps != 0 || Faiths.StatTookRoot != 0 || Faiths.StatUprisingsOccupiedForeign + Faiths.StatUprisingsOther != 0) bad.Add($"{g}: a faith counter moved with ideology {state}");
            if (Patch_PawnGenerator_TownFaith.Applied != 0) bad.Add($"{g}: the town faith patch changed {Patch_PawnGenerator_TownFaith.Applied} requests with ideology {state}");
            if (FaithFingerprint(c) != before) bad.Add($"{g}: a forced call into the faith part changed the world with ideology {state}");
            Log.Message(Tag + $"ideology={state}: no faith data, nothing offered, forced calls changed nothing");
        }

        /// <summary>
        /// With the gate off, a forced minor faith step over a faction that carries stale tracking entries (a key that resolves to no ideo, in all three of
        /// its lists, which an ungated step cleans out) and a mix in which a faith it could take holds half its people changes nothing, and one pawn generated
        /// for a town in a test scope with a forced mix gets no faith from the town (the patch counts what it changes: nothing). The control: with the gate
        /// switched on for the moment (when the state allows it), the same stale entries are cleaned out, so the case would see the step if the gate did not stop it.
        /// </summary>
        private static void ForcedMinorsAndGeneration(List<string> bad, LivingWorldComponent c, string g, string state)
        {
            FactionState fit = c.factionStates.FirstOrDefault(x => x.faction?.ideos?.PrimaryIdeo != null && !x.faction.def.fixedIdeo);
            FactionState fs = fit ?? c.factionStates.FirstOrDefault(x => x.faction != null);
            if (fs != null)
            {
                Faction f = fs.faction;
                Ideo foreign = f.ideos == null ? null : Find.IdeoManager.IdeosListForReading.FirstOrDefault(i => !i.hidden && !f.ideos.Has(i) && !Faiths.PlayerHolds(i) && Faiths.FaithFits(f.def, i));
                string primaryKey = f.ideos?.PrimaryIdeo?.GetUniqueLoadID() ?? "Ideo_1";
                int minors = f.ideos?.IdeosMinorListForReading.Count ?? 0;
                // What the faction already carries (a save made with the faiths on, loaded with the gate off) is not the step's doing: before against after.
                (List<string> added, List<string> streak, List<string> held) = (fs.addedMinors, fs.minorDropStreak, fs.colonyHeldMinors);
                (List<string> keys, List<float> shares) = (fs.faithKeys, fs.faithShares);
                void Seed(List<string> mixKeys, List<float> mixShares)
                {
                    fs.addedMinors = new List<string>(added ?? new List<string>()) { StaleKey };
                    fs.minorDropStreak = new List<string>(streak ?? new List<string>()) { StaleKey };
                    fs.colonyHeldMinors = new List<string>(held ?? new List<string>()) { StaleKey };
                    (fs.faithKeys, fs.faithShares) = (mixKeys, mixShares);
                }
                try
                {
                    Seed(new List<string> { primaryKey, foreign?.GetUniqueLoadID() ?? "Ideo_2" }, new List<float> { 0.5f, 0.5f });
                    var addedSeeded = new List<string>(fs.addedMinors);
                    var streakSeeded = new List<string>(fs.minorDropStreak);
                    var heldSeeded = new List<string>(fs.colonyHeldMinors);
                    Faiths.MinorStep(fs);
                    if ((f.ideos?.IdeosMinorListForReading.Count ?? 0) != minors || !fs.addedMinors.SequenceEqual(addedSeeded) || !fs.minorDropStreak.SequenceEqual(streakSeeded) || !fs.colonyHeldMinors.SequenceEqual(heldSeeded))
                        bad.Add($"{g}: a forced minor faith step changed {f.Name}'s faiths with ideology {state}");
                    Log.Message(Tag + $"ideology={state}: a forced minor faith step over stale entries with {(foreign == null ? "no faith that fits" : foreign.name + " at half")} changed nothing");
                    // The control: the gate on for the moment, a mix of the primary faith alone (nothing to take up), the same stale entries.
                    ForcedMinorControl(bad, g, state, fit, Seed, primaryKey);
                }
                finally
                {
                    (fs.addedMinors, fs.minorDropStreak, fs.colonyHeldMinors) = (added, streak, held);
                    (fs.faithKeys, fs.faithShares) = (keys, shares);
                }
            }
            CompSettlementLife town = c.activeSettlements.FirstOrDefault(s => s.Settlement.Faction is { def.humanlikeFaction: true });
            Faction owner = town?.Settlement.Faction;
            PawnKindDef kind = owner?.def.pawnGroupMakers?.Where(m => m.options != null).SelectMany(m => m.options).Select(o => o.kind).FirstOrDefault(k => k?.RaceProps?.Humanlike == true && !k.preventIdeo);
            if (kind == null) return;
            (List<string> townKeys, List<float> townShares, CompSettlementLife scope) = (town.faithKeys, town.faithShares, TownMixScope.MapTown);
            Pawn pawn = null;
            try
            {
                town.faithKeys = new List<string> { owner.ideos?.PrimaryIdeo?.GetUniqueLoadID() ?? "Ideo_1" };
                town.faithShares = new List<float> { 1f };
                TownMixScope.MapTown = town;
                pawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(kind, owner, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true, canGeneratePawnRelations: false));
                if (Patch_PawnGenerator_TownFaith.Applied != 0) bad.Add($"{g}: a pawn made in a town's scope with a forced mix was given a faith with ideology {state}");
            }
            finally
            {
                (town.faithKeys, town.faithShares) = (townKeys, townShares);
                TownMixScope.MapTown = scope;
                if (pawn != null && !pawn.Discarded) pawn.Discard(silentlyRemoveReferences: true);
            }
        }

        /// <summary>
        /// The positive control of the forced minor step: the gate is switched on (the setting for state "off", classic mode for "classic"; with Ideology absent,
        /// or a save prepared for removal, it cannot be, and the control is skipped with a log line) and the stale entries the step was seeded with must go.
        /// Without it, the gated case above passes just as well when nothing in the fixture would have changed.
        /// </summary>
        private static void ForcedMinorControl(List<string> bad, string g, string state, FactionState fit, Action<List<string>, List<float>> seed, string primaryKey)
        {
            if (fit == null || !ModsConfig.IdeologyActive)
            {
                Log.Message(Tag + $"ideology={state}: the forced minor step has no control ({(fit == null ? "no faction with a primary faith that may take others" : "no Ideology to switch on")})");
                return;
            }
            LivingWorldSettings stored = LivingWorldMod.Stored;
            IdeoManager manager = Find.IdeoManager;
            (bool setting, bool classic) = (stored.faiths, manager.classicMode);
            try
            {
                stored.faiths = true;
                manager.classicMode = false;
                if (!Dlc.Faiths)
                {
                    Log.Message(Tag + $"ideology={state}: the gate stays off with the setting and classic mode switched (a save prepared for removal), the forced minor step has no control");
                    return;
                }
                seed(new List<string> { primaryKey }, new List<float> { 1f });
                Faiths.MinorStep(fit);
                if (fit.addedMinors.Contains(StaleKey) || fit.minorDropStreak.Contains(StaleKey) || fit.colonyHeldMinors.Contains(StaleKey))
                    bad.Add($"{g}: the control step with the gate on left the stale entries of {fit.faction.Name} in place (ours [{string.Join(",", fit.addedMinors)}], streak [{string.Join(",", fit.minorDropStreak)}], marked [{string.Join(",", fit.colonyHeldMinors)}]), the forced step case cannot tell with ideology {state}");
                Log.Message(Tag + $"ideology={state}: the control step with the gate on cleaned the stale entries out");
            }
            finally
            {
                (stored.faiths, manager.classicMode) = (setting, classic);
            }
        }

        /// <summary>The vanilla methods the Ideology part patches (the faith hooks of D3 come later; D2's town faith patch is checked apart, it is applied whenever Ideology is).</summary>
        private static IEnumerable<MethodBase> Targets()
        {
            yield return AccessTools.Method(typeof(FactionIdeosTracker), nameof(FactionIdeosTracker.ChooseOrGenerateIdeo));
            yield return AccessTools.Method(typeof(PawnGenerator), nameof(PawnGenerator.GeneratePawn), new[] { typeof(PawnGenerationRequest) });
        }
    }
}
