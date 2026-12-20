using System;
using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// v0.5 5.5 (roadmap G10/G11/I13): the settings-window search, the inactive reasons and the integration note.
    /// Display only: nothing here changes a setting, a simulation read or a save. The label index is cached by
    /// language (every row carries its binding); the gates are the existing capability checks (<see cref="Dlc"/>,
    /// the prerequisite settings), never reflection polling; the note reuses the cached conflict lines, so its
    /// presence alone proves no conflict.
    ///
    /// Fix F2: every displayed artifact is cached per search revision + language, so a clean redraw allocates
    /// nothing: the rows, their live formatted labels and the match set are built in one pass per (query, language,
    /// live-values) revision; the integration note is keyed by language + the cached adapter states; the reason and
    /// stored-choice lines are keyed by the gate fingerprint + language. The draw loop consumes these caches — no
    /// capturing lookups run per row per draw.
    /// </summary>
    internal static class SettingsSearch
    {
        internal const int GateNone = 0, GateDlc = 1, GatePrerequisite = 2, GateSuperseded = 3;

        /// <summary>One indexed row: the keyed label as the window shows it, search aliases, the setting member it
        /// binds and (fix R5) the live formatted label the window draws now for a key whose text carries a value —
        /// evaluated once per search revision into the snapshot, never per match.</summary>
        internal sealed record Row(string Key, string Binding, string Label, string[] Aliases, Func<string> Live = null);

        /// <summary>The inventory: every searchable control of the window. The bandit-camp frequency is not a row of its
        /// own (it draws inside the Bandit camps row) but keeps a gate entry below.</summary>
        private static readonly (string Key, string Binding, string[] Aliases)[] Inventory =
        {
            ("LW_Settings_Economy", "simulateEconomy", new[] { "settlements", "food", "goods", "production" }),
            ("LW_Settings_Diplomacy", "simulateDiplomacy", new[] { "factions", "relations", "goodwill" }),
            ("LW_Settings_Warfare", "simulateWarfare", new[] { "war", "battles", "combat" }),
            ("LW_Settings_Conquest", "allowConquest", new[] { "razing", "capture" }),
            ("LW_Settings_Tributaries", "tributaries", new[] { "held towns", "tribute", "free town" }),
            ("LW_Settings_HireBands", "hireWarBands", new[] { "war bands", "mercenaries", "hire" }),
            ("LW_Settings_ArmsTrade", "armsTrade", new[] { "weapons", "arms" }),
            ("LW_Settings_Sieges", "sieges", new[] { "camps", "storm", "marches" }),
            ("LW_Settings_BanditCamps", "banditCamps", new[] { "bandits", "pirates", "camps", "frequency" }),
            ("LW_Settings_ReclaimWars", "reclaimWars", new[] { "claims", "reclaim", "taken towns" }),
            ("LW_Settings_Expansion", "allowExpansion", new[] { "settlers", "founding", "new towns" }),
            // Fix R5 (v0.5 review round 1): the four visible settings the index missed — drawn rows whose keys were
            // never indexed, so they vanished under search even on an exact label match (the settings-search tour
            // now compares the drawn controls against these keys).
            ("LW_Settings_Frontier", "frontierExpeditions", new[] { "expeditions", "scouts", "exploration" }),
            ("LW_Settings_FactionsLearn", "factionsLearn", new[] { "knowledge", "ages", "tech", "learn" }),
            ("LW_Settings_Parties", "worldParties", new[] { "world map", "travel", "visible" }),
            ("LW_Settings_WarBands", "raidsAsWarBands", new[] { "raids", "storyteller" }),
            ("LW_Settings_AidFromTowns", "aidFromTowns", new[] { "aid", "reinforcements", "military aid" }),
            ("LW_Settings_RequestedCaravansWalk", "requestedCaravansWalk", new[] { "requested traders", "walk" }),
            ("LW_Settings_ArrivalHolds", "arrivalHolds", new[] { "arrivals", "quarrel", "wait" }),
            ("LW_Settings_Markets", "marketPrices", new[] { "prices", "trade", "supply", "demand" }),
            ("LW_Settings_Figures", "figures", new[] { "notable people", "leaders", "rulers" }),
            ("LW_Settings_QuestsReadWorld", "questsReadWorld", new[] { "trade requests", "shortages" }),
            ("LW_Settings_PurchaseOrders", "purchaseOrders", new[] { "orders", "merchants", "buy" }),
            ("LW_Settings_Borders", "borders", new[] { "territory", "land", "rivalry" }),
            ("LW_Settings_Roads", "roads", new[] { "roads", "trade routes" }),
            ("LW_Settings_RoadContracts", "roadContracts", new[] { "contracts", "silver", "build roads" }),
            ("LW_Settings_TownMaps", "townMaps", new[] { "town maps", "attack maps" }),
            ("LW_Settings_FriendsInside", "friendsInside", new[] { "captives", "freed", "defence" }),
            ("LW_Settings_Hostages", "hostages", new[] { "ransom", "rescue", "cells" }),
            ("LW_Settings_Abroad", "abroad", new[] { "teach", "learn", "colonists abroad" }),
            ("LW_Settings_Bounties", "bounties", new[] { "warlords", "price", "kill" }),
            ("LW_Settings_WarDead", "warDead", new[] { "bodies", "death", "return home" }),
            ("LW_Settings_Faiths", "faiths", new[] { "ideology", "religion", "beliefs" }),
            ("LW_Settings_Xenotypes", "xenotypes", new[] { "biotech", "genes", "peoples" }),
            ("LW_Settings_NpcVisitors", "npcVisitors", new[] { "visitors", "pilgrims", "travellers" }),
            ("LW_Settings_ShowRobberyReports", "showRobberyReports", new[] { "robberies", "thefts", "reports" }),
            ("LW_Settings_ShowRoadHistory", "showRoadHistory", new[] { "road history", "history rows", "dated rows" }),
            ("LW_Settings_ShowVisitorRecalls", "showVisitorRecalls", new[] { "recollections", "recalls", "memories" }),
            ("LW_Settings_PerfLog", "perfLog", new[] { "performance", "log", "profiling" }),
            ("LW_Settings_RuntimeCompat", "runtimeCompatProbe", new[] { "compatibility", "probe", "runtime" }),
            ("LW_Settings_Letters", "letterPolicy", new[] { "letters", "news", "mail", "policy" }),
            ("LW_Settings_DigestDays", "digestDays", new[] { "digest", "days", "summary" }),
            ("LW_Settings_ShowBorders", "overlayMode", new[] { "overlay", "heatmap", "war fronts" }),
            ("LW_Settings_MapDetail", "mapDetail", new[] { "detail", "marks", "clutter", "quiet" }),
            // v0.5 merge (coordinator): the relation-marks row and the legend reset row are drawn under search too.
            ("LW_Settings_RelationMarks", "relationMarks", new[] { "relation", "friendly", "enemy", "badges", "signs", "underlines", "marks" }),
            ("LW_Settings_LegendReset", "legendDX", new[] { "legend", "position", "reset", "move" }),
            ("LW_Settings_HistoryYears", "historyYears", new[] { "history", "years", "legends", "records" }),
            ("LW_Settings_MaxParties", "maxParties", new[] { "cap", "limit", "parties", "count" }),
            ("LW_Settings_WorldTraffic", "worldTraffic", new[] { "traffic", "merchants", "travellers" }),
            ("LW_Settings_Pace", "pace", new[] { "speed", "game speed" }),
            ("LW_Settings_WarBandHours", "warBandMaxHours", new[] { "war band", "travel time" }),
            ("LW_Settings_MerchantHours", "merchantMaxHours", new[] { "merchant", "travel time" }),
        };

        // ---- Fix F2: the caches. A search revision is (query, language, live values); the gate side is keyed by the
        // settings fields the gates read; the note by the language + the cached adapter states. All comparisons are
        // exact (record structs, string equality, reference equality on the language identities) — no hashing.

        /// <summary>The live values the formatted labels and the DLC suffixes read; any change is a new revision.</summary>
        private readonly record struct LiveState(int DigestDays, int MaxParties, int PartyCount, float BanditFrequency,
            int HistoryYears, bool DevMode, float Pace, float WarBandHours, float MerchantHours, int ProgramState,
            bool Ideology, bool Biotech, bool Classic, bool? CeAmmo, bool? CeStrength, bool? WtlActive, bool? KcsgActive);

        /// <summary>The settings fields the gates and the stored choices read, exactly.</summary>
        private readonly record struct GateState(bool Economy, bool Diplomacy, bool Warfare, bool Parties, bool Roads,
            bool Figures, LetterPolicy Letters, bool BanditCamps, bool Faiths, bool Xenotypes, bool HireBands,
            bool RoadContracts, bool QuestsReadWorld, bool PurchaseOrders, bool Bounties, bool WarDead, bool Abroad,
            bool NpcVisitors, bool RaidsAsWarBands, bool RequestedCaravansWalk, bool Ideology, bool Biotech, bool Classic);

        /// <summary>One match pass: the rows of the index with their live labels resolved once, the keys matching the
        /// query and the count (the draw loop reads all of these without re-running any lookup).</summary>
        private sealed class Snapshot
        {
            internal string Query;
            internal LoadedLanguage Language;
            internal LiveState Live;
            internal List<Row> Rows;
            internal string[] LiveTexts;
            internal Dictionary<string, Row> ByKey;
            internal string[] Keys;
            internal HashSet<string> MatchedKeys;
            internal int Count;
        }

        private sealed class ReasonCache
        {
            internal GateState State;
            internal LoadedLanguage Language;
            internal Dictionary<string, string> Reasons;
            internal Dictionary<string, string> Stored;
        }

        private static LoadedLanguage cachedLanguage;
        private static List<Row> cachedRows;
        private static Dictionary<string, Row> cachedByKey;
        private static string[] cachedKeys;
        private static Snapshot snapshot;
        private static ReasonCache reasons;
        private static string integrationNote;
        private static LoadedLanguage integrationLanguage;
        private static (bool? Ammo, bool? Strength, bool? Wtl, bool? Kcsg) integrationAdapters;

        /// <summary>Tests and the tour: drop the caches (the language is part of every key; bindings are static).</summary>
        internal static void Invalidate()
        {
            cachedRows = null;
            cachedByKey = null;
            cachedKeys = null;
            cachedLanguage = null;
            snapshot = null;
            reasons = null;
            integrationNote = null;
            integrationLanguage = null;
        }

        /// <summary>The live values now, read cheaply (fields and cached backing stores only — no member resolves).</summary>
        private static LiveState LiveNow()
        {
            var (ideology, biotech, classic) = WindowFlags();
            var ce = CeCompat.CachedReadiness;
            LivingWorldSettings s = LivingWorldMod.Stored;
            return new LiveState(s.digestDays, s.maxParties, WorldParty.All.Count, s.BanditCampFrequency,
                s.historyYears, Prefs.DevMode, s.pace, s.warBandMaxHours, s.merchantMaxHours, (int)Current.ProgramState,
                ideology, biotech, classic, ce.ammo, ce.strength, WtlCompat.CachedActive, KcsgCompat.CachedActive);
        }

        private static GateState GateNow(LivingWorldSettings s, bool ideology, bool biotech, bool classic) =>
            new(s.simulateEconomy, s.simulateDiplomacy, s.simulateWarfare, s.worldParties, s.roads, s.figures,
                s.letterPolicy, s.banditCamps, s.faiths, s.xenotypes, s.hireWarBands, s.roadContracts,
                s.questsReadWorld, s.purchaseOrders, s.bounties, s.warDead, s.abroad, s.npcVisitors,
                s.raidsAsWarBands, s.requestedCaravansWalk, ideology, biotech, classic);

        private static List<Row> Index()
        {
            if (cachedRows != null && ReferenceEquals(cachedLanguage, LanguageDatabase.activeLanguage)) return cachedRows;
            var rows = new List<Row>(Inventory.Length);
            foreach (var (key, binding, aliases) in Inventory)
            {
                string label = key.Translate().Resolve();
                // The DLC rows carry the same "needs" suffix the window's grey row shows (specs/dlc.md gate).
                if (key == "LW_Settings_Faiths" && !ModsConfig.IdeologyActive) label += Suffix("Ideology");
                if (key == "LW_Settings_Xenotypes" && !ModsConfig.BiotechActive) label += Suffix("Biotech");
                rows.Add(new Row(key, binding, label, aliases, LiveLabel(key)));
            }
            cachedByKey = new Dictionary<string, Row>(rows.Count, StringComparer.Ordinal);
            cachedKeys = new string[rows.Count];
            for (int i = 0; i < rows.Count; i++)
            {
                cachedByKey[rows[i].Key] = rows[i];
                cachedKeys[i] = rows[i].Key;
            }
            cachedLanguage = LanguageDatabase.activeLanguage;
            snapshot = null; // the snapshot wraps these rows: it goes with them
            return cachedRows = rows;
        }

        /// <summary>Fix R5: the live, formatted label the window draws now for a row whose key text carries a value
        /// (the digest days, the live party cap, the bandit-camp child, the formatted controls). Changing values stay
        /// out of the language cache: the resolver runs once per search revision into the snapshot.</summary>
        private static Func<string> LiveLabel(string key) => key switch
        {
            "LW_Settings_DigestDays" => () => "LW_Settings_DigestDays".Translate(LivingWorldMod.Stored.digestDays),
            "LW_Settings_MaxParties" => () => Current.ProgramState == ProgramState.Playing && LivingWorldComponent.Instance != null
                ? "LW_Settings_MaxPartiesLive".Translate(WorldParty.All.Count, LivingWorldMod.Stored.maxParties)
                : "LW_Settings_MaxParties".Translate(LivingWorldMod.Stored.maxParties),
            "LW_Settings_BanditCamps" => () => "LW_Settings_BanditCampFrequency".Translate(LivingWorldMod.Stored.BanditCampFrequency.ToString("0.##")),
            "LW_Settings_HistoryYears" => () => "LW_Settings_HistoryYears".Translate(Mathf.Min(LivingWorldMod.Stored.historyYears,
                Prefs.DevMode ? WorldHistory.MaxYears : WorldHistory.NormalHistoryYears)),
            "LW_Settings_Pace" => () => "LW_Settings_Pace".Translate(LivingWorldMod.Stored.pace.ToStringPercent()),
            "LW_Settings_WarBandHours" => () => "LW_Settings_WarBandHours".Translate(Mathf.RoundToInt(LivingWorldMod.Stored.warBandMaxHours)),
            "LW_Settings_MerchantHours" => () => "LW_Settings_MerchantHours".Translate(Mathf.RoundToInt(LivingWorldMod.Stored.merchantMaxHours)),
            _ => null,
        };

        private static string Suffix(string dlc) => " (" + "LW_Settings_NeedsDlc".Translate(dlc).Resolve() + ")";

        /// <summary>Fix F2: the one freshness gate for the whole match side. A clean redraw (same trimmed query,
        /// language and live values) hits the snapshot and allocates nothing; anything else costs one rebuild pass.</summary>
        private static void Refresh(string query)
        {
            query = query?.Trim();
            if (string.IsNullOrEmpty(query)) query = null;
            LoadedLanguage language = LanguageDatabase.activeLanguage;
            LiveState live = LiveNow();
            if (snapshot != null && ReferenceEquals(snapshot.Language, language)
                && string.Equals(snapshot.Query, query, StringComparison.Ordinal) && snapshot.Live.Equals(live)) return;
            List<Row> rows = Index();
            int n = rows.Count;
            var liveTexts = new string[n];
            var matched = new HashSet<string>(n, StringComparer.Ordinal);
            for (int i = 0; i < n; i++)
            {
                Row row = rows[i];
                string liveText = row.Live?.Invoke() ?? string.Empty;
                liveTexts[i] = liveText;
                if (MatchesRow(row, liveText, query)) matched.Add(row.Key);
            }
            snapshot = new Snapshot
            {
                Query = query,
                Language = language,
                Live = live,
                Rows = rows,
                LiveTexts = liveTexts,
                ByKey = cachedByKey,
                Keys = cachedKeys,
                MatchedKeys = matched,
                Count = matched.Count,
            };
        }

        /// <summary>Fix F4: a row matches on one of its aliases, on its live formatted text, or on its cached label
        /// when that label carries no '{' placeholder — the '{0}' template of a formatted row is never matched against
        /// (a search for "0" must not hit "Digest every {0} days"); a placeholder-free label (the separate camp
        /// parent) stays matchable.</summary>
        private static bool MatchesRow(Row row, string liveText, string query)
        {
            if (query == null) return true;
            if (!row.Label.Contains('{') && row.Label.Contains(query, StringComparison.OrdinalIgnoreCase)) return true;
            foreach (string alias in row.Aliases)
                if (alias.Contains(query, StringComparison.OrdinalIgnoreCase)) return true;
            return liveText.Contains(query, StringComparison.OrdinalIgnoreCase);
        }

        private static Row Find(string key)
        {
            Index();
            return cachedByKey.TryGetValue(key, out Row row) ? row : null;
        }

        internal static string[] Keys()
        {
            Index();
            return cachedKeys;
        }

        internal static string BindingOf(string key) => Find(key)?.Binding;

        internal static string LabelOf(string key) => Find(key)?.Label;

        /// <summary>The row matches when the trimmed query is empty (shown), a substring of one of the row's aliases,
        /// of its live formatted text, or of its cached label when that label carries no '{' placeholder (fix F4).
        /// The answer comes from the cached single match pass (fix F2).</summary>
        internal static bool Matches(string key, string query)
        {
            query = query?.Trim();
            if (string.IsNullOrEmpty(query)) return true;
            Refresh(query);
            return snapshot.MatchedKeys.Contains(key);
        }

        /// <summary>Whether a directly drawn control (slider, button, checkbox outside the row list) is shown under the query.</summary>
        internal static bool Shown(string key, string query) => Matches(key, query);

        internal static int MatchCount(string query)
        {
            Refresh(query);
            return snapshot.Count;
        }

        /// <summary>Fix F2: the keys matching the current query, from the cached single match pass — the draw loop
        /// indexes this set instead of re-running a capturing lookup per row.</summary>
        internal static HashSet<string> MatchedKeys(string query)
        {
            Refresh(query);
            return snapshot.MatchedKeys;
        }

        internal static string NoneText(string query) => "LW_Settings_SearchNone".Translate(query).Resolve();

        /// <summary>The capability flags the gates read, straight from the existing checks (no reflection polling).</summary>
        internal static (bool ideology, bool biotech, bool classic) WindowFlags() =>
            (ModsConfig.IdeologyActive, ModsConfig.BiotechActive, Current.Game?.World?.ideoManager?.classicMode ?? false);

        /// <summary>Which gate closes a stored option right now (one of the <c>Gate*</c> constants); 0 for an open one.
        /// The DLC gates are <see cref="Dlc"/>'s own conditions; the prerequisite gates are the settings the subsystems
        /// themselves check; the superseded ones are values another setting makes inert.</summary>
        internal static int Gate(string key, LivingWorldSettings s, bool ideology, bool biotech, bool classic) => key switch
        {
            "LW_Settings_Faiths" => !ideology || classic ? GateDlc : GateNone,
            "LW_Settings_Xenotypes" => biotech ? GateNone : GateDlc,
            "LW_Settings_HireBands" => s.simulateDiplomacy && s.worldParties && s.simulateWarfare ? GateNone : GatePrerequisite,
            "LW_Settings_RoadContracts" => s.roads && s.simulateEconomy ? GateNone : GatePrerequisite,
            "LW_Settings_DigestDays" => s.letterPolicy == LetterPolicy.Digest ? GateNone : GateSuperseded,
            "LW_Settings_BanditCampFrequency" => s.banditCamps ? GateNone : GateSuperseded,
            // Fix R6: the prerequisites the subsystems themselves check (TradeRequests, PurchaseOrders, Riders/Bounties, WarDead).
            "LW_Settings_QuestsReadWorld" => s.simulateEconomy ? GateNone : GatePrerequisite,
            "LW_Settings_PurchaseOrders" => s.figures && s.simulateEconomy ? GateNone : GatePrerequisite,
            "LW_Settings_Bounties" => s.figures ? GateNone : GatePrerequisite,
            "LW_Settings_WarDead" => s.figures ? GateNone : GatePrerequisite,
            // Fix N2: Abroad is inert unless PlayerDiplomacy.Enabled (Story/Abroad.cs:56), which needs diplomacy and world parties.
            "LW_Settings_Abroad" => s.simulateDiplomacy && s.worldParties ? GateNone : GatePrerequisite,
            // Fix F3: the dependent settings explain their dependency, recorded facts only — NPC visits launch through
            // NpcVisits.GatesOpen (economy + the peaceful budget, which needs world parties; Parties/NpcVisits.cs:63-71,
            // Parties/PartyBudget.cs:65-68), walking raids and requested caravans through Bridge.PartiesAllowed
            // (Incidents/Bridge.cs:145-157, Incidents/RequestedTraders.cs:174), which needs world parties.
            "LW_Settings_NpcVisitors" => s.simulateEconomy && s.worldParties ? GateNone : GatePrerequisite,
            "LW_Settings_WarBands" => s.worldParties ? GateNone : GatePrerequisite,
            "LW_Settings_RequestedCaravansWalk" => s.worldParties ? GateNone : GatePrerequisite,
            _ => GateNone,
        };

        /// <summary>The reason's argument, composed from the existing keyed phrases; null when the gate is open.</summary>
        internal static string GateArgument(string key, LivingWorldSettings s, bool ideology, bool biotech, bool classic)
        {
            if (Gate(key, s, ideology, biotech, classic) == GateNone) return null;
            switch (key)
            {
                case "LW_Settings_Faiths":
                    return !ideology ? "LW_Settings_NeedsDlc".Translate("Ideology").Resolve() : "LW_Settings_NeedsNonClassic".Translate().Resolve();
                case "LW_Settings_Xenotypes":
                    return "LW_Settings_NeedsDlc".Translate("Biotech").Resolve();
                case "LW_Settings_HireBands":
                    return Needs("LW_Settings_Diplomacy", "LW_Settings_Parties", "LW_Settings_Warfare");
                case "LW_Settings_RoadContracts":
                    return Needs("LW_Settings_Roads", "LW_Settings_Economy");
                case "LW_Settings_QuestsReadWorld":
                    return Needs("LW_Settings_Economy");
                case "LW_Settings_PurchaseOrders":
                    return Needs("LW_Settings_Figures", "LW_Settings_Economy");
                case "LW_Settings_Bounties":
                case "LW_Settings_WarDead":
                    return Needs("LW_Settings_Figures");
                case "LW_Settings_Abroad":
                    return Needs("LW_Settings_Diplomacy", "LW_Settings_Parties");
                // Fix F3: the dependency the launches themselves check, named rows only.
                case "LW_Settings_NpcVisitors":
                    return Needs("LW_Settings_Economy", "LW_Settings_Parties");
                case "LW_Settings_WarBands":
                case "LW_Settings_RequestedCaravansWalk":
                    return Needs("LW_Settings_Parties");
                case "LW_Settings_DigestDays":
                    // Fix R6: show the actual policy — the digest queue is cleared under both non-digest policies.
                    return Label("LW_Settings_Letters") + ": " + Label("LW_LetterPolicy_" + s.letterPolicy);
                case "LW_Settings_BanditCampFrequency":
                    return Label("LW_Settings_BanditCamps") + ": " + Label("LW_Settings_Off");
                default:
                    return null;
            }
        }

        private static string Needs(params string[] keys)
        {
            var resolved = new string[keys.Length];
            for (int i = 0; i < keys.Length; i++) resolved[i] = Label(keys[i]);
            return "LW_Settings_NeedsDlc".Translate(string.Join(", ", resolved)).Resolve();
        }

        private static string Label(string key) => key.Translate().Resolve();

        /// <summary>Fix F2: the reason and stored-choice lines for every gated key, built once per gate fingerprint +
        /// language and reused by the draw loop (a clean redraw allocates nothing here).</summary>
        private static ReasonCache EnsureReasons(LivingWorldSettings s, bool ideology, bool biotech, bool classic)
        {
            GateState state = GateNow(s, ideology, biotech, classic);
            LoadedLanguage language = LanguageDatabase.activeLanguage;
            if (reasons != null && reasons.State.Equals(state) && ReferenceEquals(reasons.Language, language)) return reasons;
            var cache = new ReasonCache
            {
                State = state,
                Language = language,
                Reasons = new Dictionary<string, string>(StringComparer.Ordinal),
                Stored = new Dictionary<string, string>(StringComparer.Ordinal),
            };
            foreach (string key in Keys())
            {
                string reason = ReasonTextCore(key, s, ideology, biotech, classic);
                if (reason != null) cache.Reasons[key] = reason;
                string stored = StoredChoiceCore(key, s, ideology, biotech, classic);
                if (stored != null) cache.Stored[key] = stored;
            }
            // The bandit-camp frequency is a gate key that is not an inventory row (it draws inside the camps row).
            string banditReason = ReasonTextCore("LW_Settings_BanditCampFrequency", s, ideology, biotech, classic);
            if (banditReason != null) cache.Reasons["LW_Settings_BanditCampFrequency"] = banditReason;
            return reasons = cache;
        }

        /// <summary>The grey reason line under a gated row (null: the gate is open or the row has no gate).</summary>
        internal static string ReasonText(string key, LivingWorldSettings s, bool ideology, bool biotech, bool classic)
        {
            ReasonCache cache = EnsureReasons(s, ideology, biotech, classic);
            if (cache.Reasons.ContainsKey(key))
                return cache.Reasons.TryGetValue(key, out string text) ? text : null;
            return ReasonTextCore(key, s, ideology, biotech, classic); // a key outside the cache keeps the direct path
        }

        private static string ReasonTextCore(string key, LivingWorldSettings s, bool ideology, bool biotech, bool classic)
        {
            string argument = GateArgument(key, s, ideology, biotech, classic);
            if (argument == null) return null;
            string text = Gate(key, s, ideology, biotech, classic) switch
            {
                GateDlc => "LW_Settings_Inactive_Dlc",
                GatePrerequisite => "LW_Settings_Inactive_Prerequisite",
                GateSuperseded => "LW_Settings_Inactive_Superseded",
                _ => null,
            };
            return text == null ? null : text.Translate(argument).Resolve();
        }

        /// <summary>What the player stored behind a closed gate (a bool row's choice, on or off — fix N4: the grey
        /// row hides its checkbox entirely, so an OFF choice must show too); null for a non-bool row or an open gate.</summary>
        internal static string StoredChoice(string key, LivingWorldSettings s, bool ideology, bool biotech, bool classic)
        {
            ReasonCache cache = EnsureReasons(s, ideology, biotech, classic);
            if (cache.Stored.ContainsKey(key))
                return cache.Stored.TryGetValue(key, out string text) ? text : null;
            return StoredChoiceCore(key, s, ideology, biotech, classic); // a key outside the cache keeps the direct path
        }

        private static string StoredChoiceCore(string key, LivingWorldSettings s, bool ideology, bool biotech, bool classic)
        {
            if (Gate(key, s, ideology, biotech, classic) == GateNone) return null;
            bool? stored = key switch
            {
                "LW_Settings_Faiths" => s.faiths,
                "LW_Settings_Xenotypes" => s.xenotypes,
                "LW_Settings_HireBands" => s.hireWarBands,
                "LW_Settings_RoadContracts" => s.roadContracts,
                "LW_Settings_QuestsReadWorld" => s.questsReadWorld,
                "LW_Settings_PurchaseOrders" => s.purchaseOrders,
                "LW_Settings_Bounties" => s.bounties,
                "LW_Settings_WarDead" => s.warDead,
                "LW_Settings_Abroad" => s.abroad,
                // Fix F3: the dependent bool rows show their stored choice behind the closed gate like the others.
                "LW_Settings_NpcVisitors" => s.npcVisitors,
                "LW_Settings_WarBands" => s.raidsAsWarBands,
                "LW_Settings_RequestedCaravansWalk" => s.requestedCaravansWalk,
                _ => null,
            };
            return stored == true ? "LW_Settings_StoredChoice".Translate(Label("LW_Settings_On")).Resolve()
                : stored == false ? "LW_Settings_StoredChoice".Translate(Label("LW_Settings_Off")).Resolve()
                : null;
        }

        /// <summary>The calm summary line: shown only when the cached conflict lines are empty (I13: presence alone
        /// proves no conflict; a failed or present conflict check shows nothing rather than a promise). Fix N1: null
        /// conflict lines mean the check threw, so the note stays silent. Fix R7/N5/F5: the conflict wording stays
        /// scoped to the checks, and known adapter outcomes (cached results only, no discovery) join the line — the
        /// complete displayed note is one string, multiline when adapter lines join; an absent or unchecked adapter
        /// stays silent.</summary>
        internal static string IntegrationNote(List<string> conflicts)
        {
            if (conflicts == null || conflicts.Count > 0) return null;
            return IntegrationNoteCore();
        }

        /// <summary>Fix F2/F5: the note for an empty conflict check, cached by language + the cached adapter states
        /// (the resolving getters are never read, only the cached backing fields).</summary>
        private static string IntegrationNoteCore()
        {
            var ce = CeCompat.CachedReadiness;
            var adapters = (ce.ammo, ce.strength, WtlCompat.CachedActive, KcsgCompat.CachedActive);
            LoadedLanguage language = LanguageDatabase.activeLanguage;
            if (integrationNote != null && ReferenceEquals(integrationLanguage, language) && integrationAdapters == adapters)
                return integrationNote;
            string note = "LW_Settings_Integration_Note".Translate().Resolve();
            string lines = AdapterLines(
                ("LW_Settings_Integration_CeAmmo", CeCompat.Expected, ce.ammo),
                ("LW_Settings_Integration_CeStrength", CeCompat.Expected, ce.strength),
                ("LW_Settings_Integration_Wtl", WtlCompat.Expected, WtlCompat.CachedActive),
                ("LW_Settings_Integration_Kcsg", KcsgCompat.Expected, KcsgCompat.CachedActive));
            integrationNote = lines == null ? note : note + "\n" + lines;
            integrationLanguage = language;
            integrationAdapters = adapters;
            return integrationNote;
        }

        /// <summary>Fix R7/N5: the adapter limitations already known from cached resolutions — null when none. One
        /// line per (note key, expected, cached active?) triple whose adapter is expected and resolved NOT active; an
        /// absent adapter, an unchecked part or a ready one adds nothing, and nothing here resolves a member (the
        /// resolving getters are never read, only the cached backing fields).</summary>
        internal static string AdapterLines(params (string NoteKey, bool Expected, bool? Active)[] adapters)
        {
            var lines = new List<string>();
            foreach (var (noteKey, expected, active) in adapters)
                if (expected && active == false) lines.Add(noteKey.Translate().Resolve());
            return lines.Count == 0 ? null : string.Join("\n", lines);
        }
    }
}
