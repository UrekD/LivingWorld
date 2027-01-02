using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI.Group;

namespace LivingWorld.Testing
{
    /// <summary>Hostages (specs/hostages.md): h1-h24 and h26-h33 last in the plan's setup, h25 across the halfway save; every case starts and ends
    /// with a clean fixture (faction F, two reachable towns, F hostile).</summary>
    public static partial class PrisonerChecks
    {
        private const string HT = "[LivingWorld:test] hostages ";
        private static int hCases;
        private static bool hRan;

        /// <summary>A named precondition the world cannot give: the case counts as reached.</summary>
        private sealed class HSkip : System.Exception
        {
            public HSkip(string why) : base(why) { }
        }

        private sealed class HX
        {
            public LivingWorldComponent comp;
            public Map map;
            public Faction f;
            public FactionState fs;
            public Settlement k, l;
            public CompSettlementLife kl, ll;
            public readonly List<Pawn> pawns = new List<Pawn>();
            public readonly List<Caravan> caravans = new List<Caravan>();
            public readonly List<Figure> figures = new List<Figure>();
            public readonly List<Lord> lords = new List<Lord>();
            public readonly List<WorldParty> bands = new List<WorldParty>();
            public readonly List<(CompSettlementLife life, float garrison, bool init)> towns = new List<(CompSettlementLife, float, bool)>();
            public Pawn oldLeader;
            public HashSet<Letter> letters;
            public HashSet<IArchivable> archive;
            public List<Figure> figuresBefore;
            public HashSet<Pawn> retainedBefore;
            public List<Grievance> grievances;
            public List<PrisonerRecord> recordsBefore;
            public List<PendingRevenge> revengeBefore;
            public List<QueuedIncident> queuedBefore;
            public ChronicleLog.State chronicleBefore;
            public readonly List<HObject> objects = new List<HObject>();
            public Dictionary<string, string> digest;
            // Vendettas the fixture itself plants before it takes the digest, taken out again after the check.
            public readonly List<PendingRevenge> seedEntries = new List<PendingRevenge>();
            public readonly List<QueuedIncident> seedIncidents = new List<QueuedIncident>();
            public readonly List<WorldParty> seedBands = new List<WorldParty>();
            public QueuedIncident worldIncident;
            public Dictionary<string, string> bareDigest;
            public HashSet<WorldParty> partiesBefore;
            public bool setting, offerNow, always, prepared, warBands;
            public Faction lastRaid, worldLastRaid;
            public Dictionary<IncidentDef, int> lastFires;
            public System.Func<Pawn, List<Pawn>> breakout;
            public int bigTick;
            public SimClock.State clock;
        }

        /// <summary>An object of the world whose value fields (numbers, enums, strings, pawn and def references, int lists) a case may
        /// change: taken before, put back after.</summary>
        private sealed class HObject
        {
            public string label;
            public object target;
            public Dictionary<System.Reflection.FieldInfo, object> fields;
        }

        private static readonly System.Reflection.FieldInfo HQueueField = AccessTools.Field(typeof(IncidentQueue), "queuedIncidents");
        private static readonly System.Reflection.FieldInfo HLastBigField = AccessTools.Field(typeof(StoryState), "lastThreatBigTick");

        private static void HExpect(string id, bool ok, string msg)
        {
            if (!ok) problems.Add($"{id}: {msg}");
        }

        private static List<QueuedIncident> HQueue() => (List<QueuedIncident>)HQueueField.GetValue(Find.Storyteller.incidentQueue);

        private static bool HTagged(QueuedIncident q) => q.FiringIncident?.parms?.questTag == Revenge.QuestTag;

        private static int HQueuedRevenge(Faction fac) => HQueue().Count(q => HTagged(q) && q.FiringIncident.parms.faction == fac);

        /// <summary>One faction's vendettas, pending and queued (mid-case: the fixture owns all of them, but a case may keep other
        /// factions' apart).</summary>
        private static void HPurgeRevenge(LivingWorldComponent comp, Faction fac)
        {
            comp.revenge.RemoveAll(r => r.factionId == fac.loadID);
            HQueue().RemoveAll(q => HTagged(q) && q.FiringIncident.parms.faction == fac);
        }

        /// <summary>Every vendetta there is: the world's own are set aside while the fixture runs (<see cref="HFixture"/>), so what is left
        /// is a case's.</summary>
        private static void HPurgeAllRevenge(LivingWorldComponent comp)
        {
            comp.revenge.Clear();
            HQueue().RemoveAll(HTagged);
        }

        private static int HChronicle(LivingWorldComponent comp, string defName) => comp.chronicle.entries.Count(e => e.defName == defName);

        private static HashSet<Pawn> HHostilePawns(Map map) => new HashSet<Pawn>(map.mapPawns.AllPawnsSpawned.Where(p => p.HostileTo(Faction.OfPlayer)));

        private static string HText(DiaOption o) => (string)Traverse.Create(o).Field("text").GetValue();

        private static int HNow => Find.TickManager.TicksGame;

        // ---- What a case may change, taken and put back ----

        private static Dictionary<System.Reflection.FieldInfo, object> HValueFields(object o)
        {
            var d = new Dictionary<System.Reflection.FieldInfo, object>();
            foreach (System.Reflection.FieldInfo fi in o.GetType().GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic))
            {
                if (fi.IsInitOnly) continue;
                object v = fi.GetValue(o);
                if (v is List<int> ints) v = new List<int>(ints);
                else if (!(fi.FieldType.IsValueType || fi.FieldType == typeof(string) || typeof(Thing).IsAssignableFrom(fi.FieldType) || typeof(Def).IsAssignableFrom(fi.FieldType))) continue;
                d[fi] = v;
            }
            return d;
        }

        private static string HDescribe(Dictionary<System.Reflection.FieldInfo, object> fields) =>
            string.Join(" ", fields.Select(kv => kv.Key.Name + "=" + (kv.Value is List<int> l ? "[" + string.Join(",", l) + "]" : kv.Value is Thing t ? "#" + t.thingIDNumber : kv.Value?.ToString())));

        private static void HTake(HX x, string label, object target) => x.objects.Add(new HObject { label = label, target = target, fields = HValueFields(target) });

        /// <summary>Every object taken goes back to its value, the stance towards the colony with it (the maps' attack target caches are
        /// told when hostility differs).</summary>
        private static void HPutObjects(HX x)
        {
            bool was = x.f.HostileTo(Faction.OfPlayer);
            foreach (HObject o in x.objects)
                foreach (KeyValuePair<System.Reflection.FieldInfo, object> kv in o.fields)
                    kv.Key.SetValue(o.target, kv.Value is List<int> l ? new List<int>(l) : kv.Value);
            x.fs.grievances.Clear();
            x.fs.grievances.AddRange(x.grievances);
            x.map.StoryState.lastRaidFaction = x.lastRaid;
            x.map.StoryState.lastFireTicks.Clear();
            foreach (KeyValuePair<IncidentDef, int> kv in x.lastFires) x.map.StoryState.lastFireTicks[kv.Key] = kv.Value;
            if (x.f.HostileTo(Faction.OfPlayer) == was) return;
            foreach (Map m in Find.Maps) m.attackTargetsCache.Notify_FactionHostilityChanged(Faction.OfPlayer, x.f);
        }

        private static string HIds(IEnumerable<object> items) => string.Join(",", items.Select(i => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(i)));

        /// <summary>The world as far as the fixture touches it, by name: compared before the first case and after the last one.</summary>
        private static Dictionary<string, string> HDigest(HX x)
        {
            LivingWorldComponent comp = x.comp;
            var d = new Dictionary<string, string>();
            foreach (HObject o in x.objects) d[o.label] = HDescribe(HValueFields(o.target));
            FactionRelation toF = x.f.RelationWith(Faction.OfPlayer), fromF = Faction.OfPlayer.RelationWith(x.f);
            d["stance"] = $"{toF.kind}/{toF.baseGoodwill} {fromF.kind}/{fromF.baseGoodwill} hostile {x.f.HostileTo(Faction.OfPlayer)}";
            d["faction"] = $"weariness {x.fs.warWeariness}, treasury {x.fs.treasury}";
            d["grudges"] = string.Join(",", x.fs.grievances.Select(g => $"{g.otherFactionId}:{g.amount}:{g.reason}"));
            d["towns"] = string.Join(";", comp.factionStates.SelectMany(fs => fs.settlements).Select(s => $"{s.Settlement.ID}:{s.garrison}:{s.initialized}:{s.fame}:{s.captiveNews}:{s.captiveNewsTick}"));
            d["figures"] = string.Join(";", x.figuresBefore.Select(f => $"{f.id}:{f.status}:{f.visits}:{f.kills}"));
            d["grievances"] = HIds(x.fs.grievances);
            d["records"] = HIds(comp.prisoners) + " | " + string.Join(" ; ", comp.prisoners.Select(r => HDescribe(HValueFields(r))));
            d["revenge"] = HIds(comp.revenge) + " | " + string.Join(" ; ", comp.revenge.Select(r => HDescribe(HValueFields(r))));
            d["queued"] = HIds(HQueue().Where(HTagged));
            d["incidents"] = HIds(HQueue().OrderBy(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode)); // all of them (the world's
            // own too), by identity: restoring appends, so the order is not the queue's
            d["parties"] = string.Join(";", WorldParty.All.OrderBy(p => p.ID).Select(p => $"{p.ID}:{p.Faction?.loadID}:{p.strength}:{p.strengthPaid}:{p.phase}:{p.deferredDef?.defName}:{p.deferredParms?.questTag}:{p.deferredParms?.points}"));
            ChronicleLog c = comp.chronicle;
            d["chronicle"] = $"{c.Count} entries (last {c.entries.LastOrDefault()?.id}), minor {c.MinorCount}, major {c.MajorCount}, digest {c.PendingDigest.Count}, follow {c.FollowCandidates.Count}";
            d["letters"] = string.Join(",", Find.LetterStack.LettersListForReading.Select(l => l.ID));
            d["archive"] = Find.Archive.ArchivablesListForReading.Count.ToString();
            d["clock"] = $"{HNow} offset {SimClock.Offset}";
            d["retained IDs"] = string.Join(",", Find.WorldPawns.ForcefullyKeptPawns.Select(p => p.thingIDNumber).OrderBy(id => id));
            d["world"] = $"parties {WorldParty.All.Count}, contexts {comp.contexts.Count}, figures {comp.figures.Count}, kept pawns {Find.WorldPawns.ForcefullyKeptPawns.Count}, leader {x.f.leader?.thingIDNumber}";
            d["raid history"] = $"last raid faction {x.map.StoryState.lastRaidFaction?.loadID}, last fires [{string.Join(",", x.map.StoryState.lastFireTicks.OrderBy(kv => kv.Key.defName).Select(kv => kv.Key.defName + ":" + kv.Value))}]";
            d["knobs"] = $"hostages {LivingWorldMod.Stored.hostages}, offerNow {Prisoners.TestOfferNow}, breakoutAlways {Hostages.TestBreakoutAlways}, breakout {Hostages.Breakout != null}, " +
                         $"bigTick {HLastBigField.GetValue(x.map.StoryState)}, prepared {comp.preparedForRemoval}, warBands {LivingWorldMod.Settings.raidsAsWarBands}";
            return d;
        }

        /// <summary>After the last case, and again after the seeds are out: the world is what the fixture found (state, lists, clock,
        /// switches), by <see cref="HDigest"/>.</summary>
        private static void HVerifyRestored(HX x, Dictionary<string, string> expected, string when)
        {
            Dictionary<string, string> now = HDigest(x);
            foreach (KeyValuePair<string, string> kv in expected)
                if (!now.TryGetValue(kv.Key, out string v) || v != kv.Value) problems.Add($"hostages: not restored {when}: {kv.Key}: was [{kv.Value}], now [{(now.TryGetValue(kv.Key, out string w) ? w : "-")}]");
        }

        // ---- Fixture ----

        /// <summary>Faction F with two reachable towns; what a case could disturb is set aside or taken (<see cref="HObject"/>), so the
        /// cases reach only what they made.</summary>
        private static HX HFixture(LivingWorldComponent comp, Map map, Faction preferred)
        {
            IEnumerable<Faction> candidates = (preferred != null ? new[] { preferred } : new Faction[0])
                .Concat(Find.FactionManager.AllFactionsListForReading.Where(x => x != preferred));
            foreach (Faction fac in candidates)
            {
                FactionState fs = comp.StateFor(fac);
                if (fs == null || !FactionState.IsSimulated(fac) || fac.def.permanentEnemy || fac.IsPlayer) continue;
                List<CompSettlementLife> reach = fs.settlements
                    .Where(s => s.Active && s.Settlement.Faction == fac && Find.WorldReachability.CanReach(s.Settlement.Tile, map.Tile))
                    .OrderBy(s => Find.WorldGrid.ApproxDistanceInTiles(s.Settlement.Tile, map.Tile)).ToList();
                if (reach.Count < 2) continue;
                var x = new HX { comp = comp, map = map, f = fac, fs = fs, kl = reach[0], ll = reach[1], k = reach[0].Settlement, l = reach[1].Settlement };
                foreach (CompSettlementLife s in fs.settlements) x.towns.Add((s, s.garrison, s.initialized));
                x.warBands = LivingWorldMod.Settings.raidsAsWarBands;
                x.oldLeader = fac.leader;
                x.letters = new HashSet<Letter>(Find.LetterStack.LettersListForReading);
                x.archive = new HashSet<IArchivable>(Find.Archive.ArchivablesListForReading);
                x.figuresBefore = comp.figures.ToList();
                x.retainedBefore = new HashSet<Pawn>(Find.WorldPawns.ForcefullyKeptPawns);
                x.setting = LivingWorldMod.Stored.hostages;
                x.offerNow = Prisoners.TestOfferNow;
                x.always = Hostages.TestBreakoutAlways;
                x.breakout = Hostages.Breakout;
                x.bigTick = (int)HLastBigField.GetValue(map.StoryState);
                x.clock = SimClock.Save();
                x.prepared = comp.preparedForRemoval;
                HTake(x, "relation F to colony", fac.RelationWith(Faction.OfPlayer));
                HTake(x, "relation colony to F", Faction.OfPlayer.RelationWith(fac));
                HTake(x, "faction state", fs);
                HTake(x, "stats record", Find.StoryWatcher.statsRecord); // numRaidsEnemy, numThreatBigs: a vanilla raid counts itself
                x.grievances = fs.grievances.ToList();
                for (int i = 0; i < x.grievances.Count; i++) HTake(x, "grievance " + i, x.grievances[i]);
                foreach (CompSettlementLife s in comp.factionStates.SelectMany(other => other.settlements)) HTake(x, "town " + s.Settlement.ID, s);
                foreach (Figure fig in x.figuresBefore) HTake(x, "figure " + fig.id, fig);
                x.worldIncident = HPlantWorldIncident(x);
                x.bareDigest = HDigest(x);
                HSeed(x);
                x.partiesBefore = new HashSet<WorldParty>(WorldParty.All);
                x.lastRaid = map.StoryState.lastRaidFaction;
                x.lastFires = new Dictionary<IncidentDef, int>(map.StoryState.lastFireTicks);
                x.digest = HDigest(x);
                x.recordsBefore = comp.prisoners.ToList();
                comp.prisoners.Clear();
                x.revengeBefore = comp.revenge.ToList();
                comp.revenge.Clear();
                x.queuedBefore = HQueue().Where(HTagged).ToList();
                HQueue().RemoveAll(HTagged);
                x.chronicleBefore = comp.chronicle.Snapshot();
                return x;
            }
            return null;
        }

        /// <summary>An incident of the world's, due long after anything the fixture queues (the queue is sorted by fire tick): the seeded
        /// raid is queued before it.</summary>
        private static QueuedIncident HPlantWorldIncident(HX x)
        {
            return HQueueNew(() => Find.Storyteller.incidentQueue.Add(IncidentDefOf.RaidEnemy, HNow + GenDate.TicksPerDay * 5, StorytellerUtility.DefaultParmsNow(IncidentCategoryDefOf.ThreatBig, x.map)));
        }

        /// <summary>The incident <paramref name="add"/> put in the queue (it sorts by fire tick: not necessarily the last).</summary>
        private static QueuedIncident HQueueNew(System.Action add)
        {
            var before = new HashSet<QueuedIncident>(HQueue());
            add();
            return HQueue().Single(q => !before.Contains(q));
        }

        /// <summary>A world with vendettas of its own (one of F's queued with the storyteller and a war band of F's on the road for it, one
        /// of another faction's pending and due): the fixture sets them aside like any other.</summary>
        private static void HSeed(HX x)
        {
            PendingRevenge entry = null;
            x.seedIncidents.Add(HQueueNew(() => entry = HQueueRevenge(x, x.f, x.l, -1, -1)));
            x.seedEntries.Add(entry);
            var parms = StorytellerUtility.DefaultParmsNow(IncidentCategoryDefOf.ThreatBig, x.map);
            parms.faction = x.f;
            parms.questTag = Revenge.QuestTag;
            parms.points = 777f;
            WorldParty band = WorldParty.Launch(LWPartyDefOf.LW_WarBand, x.f, x.l, x.map.Parent);
            band.strength = 777f;
            band.deferredDef = IncidentDefOf.RaidEnemy;
            band.deferredParms = parms;
            x.seedBands.Add(band);
            x.worldLastRaid = x.map.StoryState.lastRaidFaction;
            x.map.StoryState.lastRaidFaction = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(y => y != x.f && y != x.worldLastRaid && !y.IsPlayer && y.def.humanlikeFaction) ?? x.worldLastRaid;
            Faction g = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(y => y != x.f && !y.IsPlayer && !y.defeated && FactionState.IsSimulated(y) && x.comp.StateFor(y)?.settlements.Count > 0);
            if (g == null) return;
            var due = new PendingRevenge { factionId = g.loadID, homeId = x.comp.StateFor(g).settlements[0].Settlement.ID, fireTicks = HNow };
            x.comp.revenge.Add(due);
            x.seedEntries.Add(due);
        }

        /// <summary>The seeded vendettas and band go (what the fixture made, by identity), after the check that they came back.</summary>
        private static void HUnseed(HX x)
        {
            x.comp.revenge.RemoveAll(e => x.seedEntries.Contains(e));
            HQueue().RemoveAll(q => x.seedIncidents.Contains(q));
            foreach (WorldParty b in x.seedBands)
                if (!b.Destroyed) b.Disband();
            x.map.StoryState.lastRaidFaction = x.worldLastRaid;
        }

        /// <summary>The fixture's own check: everything it takes or sets aside is changed here, as a case could, so the restore has
        /// something to give back whatever the cases did.</summary>
        private static void HPerturb(HX x)
        {
            LivingWorldComponent comp = x.comp;
            x.fs.warWeariness += 0.25f;
            x.fs.treasury += 123f;
            foreach (Grievance gr in x.fs.grievances) gr.amount += 10f;
            x.fs.grievances.Add(new Grievance { otherFactionId = Faction.OfPlayer.loadID, amount = 5f, reason = "probe" });
            foreach (CompSettlementLife s in comp.factionStates.SelectMany(other => other.settlements))
            {
                s.garrison += 7f;
                s.fame += 0.25f;
                s.captiveNews = CaptiveNews.Executed;
                s.captiveNewsTick = 1;
                s.initialized = !s.initialized;
            }
            foreach (Figure fig in x.figuresBefore)
            {
                fig.visits += 7;
                fig.kills += 1;
            }
            HStance(x.f, !x.f.HostileTo(Faction.OfPlayer));
            x.f.leader = null;
            comp.prisoners.Add(new PrisonerRecord { factionId = x.f.loadID, name = "probe" });
            comp.revenge.Add(new PendingRevenge { factionId = x.f.loadID, homeId = x.k.ID, fireTicks = HNow, queued = true });
            HQueueIncident(x, x.f);
            comp.chronicle.Record(LWChronicleDefOf.LW_HostagePeace, "probe", x.f, silent: true);
            Find.LetterStack.ReceiveLetter("probe", "probe", LetterDefOf.NeutralEvent);
            LivingWorldMod.Stored.hostages = !x.setting;
            Prisoners.TestOfferNow = !x.offerNow;
            Hostages.TestBreakoutAlways = !x.always;
            Hostages.Breakout = p => null;
            HLastBigField.SetValue(x.map.StoryState, x.bigTick - 5);
            x.map.StoryState.lastRaidFaction = x.lastRaid == x.f ? null : x.f;
            x.map.StoryState.lastFireTicks[IncidentDefOf.RaidEnemy] = HNow + 7;
            Find.StoryWatcher.statsRecord.numRaidsEnemy += 3;
            Find.StoryWatcher.statsRecord.numThreatBigs += 2;
            SimClock.Restore(new SimClock.State(false, x.clock.Offset + 3)); // a dirty-state probe: a later time, not history
            comp.preparedForRemoval = !x.prepared;
            LivingWorldMod.Settings.raidsAsWarBands = !x.warBands;
        }

        /// <summary>Everything a case made is gone, F hostile (<paramref name="last"/>: not even that), what the fixture took put
        /// back.</summary>
        private static void HClean(HX x, bool last = false)
        {
            LivingWorldComponent comp = x.comp;
            foreach (WorldParty b in x.bands.Concat(WorldParty.All.Where(p => !x.partiesBefore.Contains(p) && p.deferredParms != null && p.Faction == x.f && p.deferredParms.questTag == Revenge.QuestTag)).ToList())
                if (!b.Destroyed) b.Disband();
            x.bands.Clear();
            foreach (Lord lord in x.lords)
            {
                // A raid lord of a known town swaps one of its pawns for the town's warlord (Figures): the world's pawn goes back to the
                // world, as it was kept.
                foreach (Pawn member in lord.ownedPawns.ToList())
                {
                    if (x.pawns.Contains(member)) continue;
                    bool retained = x.retainedBefore.Contains(member);
                    HAway(member, keepForever: retained);
                    if (retained) Log.Message($"{HT}returned retained raid member {member.thingIDNumber}");
                }
                lord.lordManager?.RemoveLord(lord);
            }
            comp.contexts.RemoveAll(c => x.lords.Any(l => l.loadID == c.lordId));
            x.lords.Clear();
            foreach (Caravan c in x.caravans) RoadChecks.DisposeCaravan(c);
            x.caravans.Clear();
            comp.prisoners.Clear(); 
            foreach (Pawn p in x.pawns) HDropPawn(p);
            x.pawns.Clear();
            foreach (Figure fig in x.figures) comp.figures.Remove(fig);
            x.figures.Clear();
            foreach (Figure fig in comp.figures.Where(fg => !x.figuresBefore.Contains(fg)).ToList()) comp.figures.Remove(fig);
            x.f.leader = x.oldLeader;
            HPurgeAllRevenge(comp);
            foreach (Letter letter in Find.LetterStack.LettersListForReading.Where(l => !x.letters.Contains(l)).ToList()) Find.LetterStack.RemoveLetter(letter);
            // Received letters are archived apart from the stack: a letter made on a moved clock would stay in the archive, future-dated.
            foreach (IArchivable a in Find.Archive.ArchivablesListForReading.Where(a => !x.archive.Contains(a)).ToList()) Find.Archive.Remove(a);
            HPutObjects(x);
            if (!last) HStance(x.f, true);
            Figures.ResetCache();
        }

        /// <summary>The fixture's last step: the world's own records, vendettas (pending and queued) and chronicle state are given
        /// back.</summary>
        private static void HRestoreWorld(HX x)
        {
            x.comp.prisoners.Clear();
            x.comp.prisoners.AddRange(x.recordsBefore);
            x.comp.revenge.Clear();
            x.comp.revenge.AddRange(x.revengeBefore);
            HQueue().RemoveAll(HTagged);
            HQueue().AddRange(x.queuedBefore);
            x.comp.chronicle.Restore(x.chronicleBefore);
        }

        /// <summary>The settings and test hooks the cases switch, as they were (also after a case that threw).</summary>
        private static void HRestoreKnobs(HX x)
        {
            LivingWorldMod.Stored.hostages = x.setting;
            Prisoners.TestOfferNow = x.offerNow;
            Hostages.TestBreakoutAlways = x.always;
            Hostages.Breakout = x.breakout;
            HLastBigField.SetValue(x.map.StoryState, x.bigTick);
            SimClock.Restore(x.clock);
            x.comp.preparedForRemoval = x.prepared;
            LivingWorldMod.Settings.raidsAsWarBands = x.warBands;
        }

        private static void HDropPawn(Pawn p)
        {
            if (p == null) return;
            Find.WorldPawns.ForcefullyKeptPawns.Remove(p); // They Remember keeps whoever was let go, also outside the world's lists
            if (p.Discarded) return;
            LivingWorldComponent.Instance.prisoners.RemoveAll(r => r.pawn == p);
            foreach (Faction fac in Find.FactionManager.AllFactionsListForReading)
                if (fac.kidnapped != null && fac.kidnapped.KidnappedPawnsListForReading.Contains(p)) fac.kidnapped.RemoveKidnappedPawn(p);
            if (p.IsCaravanMember()) p.GetCaravan().RemovePawn(p);
            if (p.relations != null && p.GetFather() != null) p.SetFather(null);
            if (p.Dead)
            {
                Corpse c = p.Corpse;
                if (c != null && !c.Destroyed) c.Destroy();
            }
            if (Find.WorldPawns.Contains(p))
            {
                // As the world's own pass does: out of the world's lists (also the forced keep) and discarded, not destroyed and left in
                // them.
                Find.WorldPawns.RemoveAndDiscardPawnViaGC(p);
                return;
            }
            if (!p.Dead && !p.Destroyed) p.Destroy();
            if (!p.Discarded) p.Discard(silentlyRemoveReferences: true);
        }

        private static Pawn HFresh(HX x, Faction fac = null, Gender? gender = null, float age = 40f)
        {
            fac ??= x.f;
            Pawn p = PawnGenerator.GeneratePawn(new PawnGenerationRequest(fac.RandomPawnKind(), fac, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true,
                                                                          canGeneratePawnRelations: false, fixedGender: gender, fixedBiologicalAge: age, fixedChronologicalAge: age));
            x.pawns.Add(p);
            return p;
        }

        /// <summary>A warlord of the town as the world keeps one: a pawn in the world's hands with a figure of the town.</summary>
        private static Figure HWarlord(HX x, Settlement town, float age = 40f)
        {
            Pawn p = HFresh(x, town.Faction, age: age);
            Find.WorldPawns.PassToWorld(p, PawnDiscardDecideMode.KeepForever);
            var fig = new Figure
            {
                id = x.comp.NextId(), pawn = p, role = FigureRole.Warlord, status = FigureStatus.Active, factionId = town.Faction.loadID, homeId = town.ID,
                homeName = town.Label, name = p.Name.ToStringFull,
            };
            x.comp.figures.Add(fig);
            x.figures.Add(fig);
            Figures.ResetCache();
            return fig;
        }

        private static void HCapture(HX x, Pawn p)
        {
            if (Find.WorldPawns.Contains(p)) Find.WorldPawns.RemovePawn(p);
            if (!CellFinder.TryFindRandomCellNear(x.map.Center, x.map, 10, c => c.Standable(x.map), out IntVec3 cell)) cell = x.map.Center;
            GenSpawn.Spawn(p, cell, x.map);
            p.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Prisoner);
        }

        private static void HLeader(HX x, Pawn p) => x.f.leader = p;

        /// <summary>A pawn set free or sold is off the map at once: a hostile faction's pawn left standing among the colonists makes them
        /// start to flee, and vanilla logs it when it finds no threat.</summary>
        private static void HAway(Pawn p, bool keepForever = true)
        {
            if (p.Spawned) p.DeSpawn();
            if (!p.Destroyed && !Find.WorldPawns.Contains(p)) Find.WorldPawns.PassToWorld(p, keepForever ? PawnDiscardDecideMode.KeepForever : PawnDiscardDecideMode.Decide);
        }

        /// <summary>Stance towards the colony set directly (hostile: goodwill -100, else 0) without vanilla's notification: lords restart
        /// jobs on a relation change, ten per tick fail the run; attack target caches are told (vanilla errors on disagreement).</summary>
        private static void HStance(Faction f, bool hostile)
        {
            bool was = f.HostileTo(Faction.OfPlayer);
            foreach (FactionRelation rel in new[] { f.RelationWith(Faction.OfPlayer), Faction.OfPlayer.RelationWith(f) })
            {
                rel.baseGoodwill = hostile ? -100 : 0;
                rel.kind = hostile ? FactionRelationKind.Hostile : FactionRelationKind.Neutral;
            }
            if (was == hostile) return;
            foreach (Map map in Find.Maps) map.attackTargetsCache.Notify_FactionHostilityChanged(Faction.OfPlayer, f);
        }

        private static Caravan HCaravan(HX x, Pawn p)
        {
            Pawn colonist = RoadChecks.TempColonist();
            if (colonist == null) throw new HSkip("no colonist for a caravan");
            Caravan c = RoadChecks.MakeCaravan(x.k.Tile, colonist, p);
            x.caravans.Add(c);
            return c;
        }

        /// <summary>Runs <paramref name="body"/> with the game clock moved on (a young game cannot be back-dated: a tick below zero is a
        /// sentinel), then puts it back.</summary>
        private static void HAdvance(int ticks, System.Action body)
        {
            int was = Find.TickManager.TicksGame;
            Find.TickManager.DebugSetTicksGame(was + ticks);
            try
            {
                body();
            }
            finally
            {
                Find.TickManager.DebugSetTicksGame(was);
            }
        }

        private static List<int> HDraws(HX x, int n)
        {
            var list = new List<int>();
            for (int i = 0; i < n; i++) list.Add(Bridge.RaidSource(x.f, x.map.Tile)?.ID ?? -1);
            return list;
        }

        /// <summary>A raid of the faction in the storyteller's queue, tagged as a vendetta's, with no entry of Revenge's behind
        /// it.</summary>
        private static void HQueueIncident(HX x, Faction fac)
        {
            IncidentParms parms = StorytellerUtility.DefaultParmsNow(IncidentCategoryDefOf.ThreatBig, x.map);
            parms.faction = fac;
            parms.questTag = Revenge.QuestTag;
            Find.Storyteller.incidentQueue.Add(IncidentDefOf.RaidEnemy, HNow + 10, parms, retryDurationTicks: GenDate.TicksPerDay);
        }

        private static PendingRevenge HQueueRevenge(HX x, Faction fac, Settlement home, int rescuePawn, int figureId)
        {
            var r = new PendingRevenge { factionId = fac.loadID, homeId = home.ID, fireTicks = HNow, queued = true, lw_rescuePawn = rescuePawn, figureId = figureId };
            x.comp.revenge.Add(r);
            HQueueIncident(x, fac);
            return r;
        }

        private static List<PendingRevenge> HRescues(HX x, Pawn p) =>
            x.comp.revenge.Where(e => e.factionId == x.f.loadID && e.lw_rescuePawn == p.thingIDNumber).ToList();

        private static Lord HRaidLord(HX x, Faction fac, Map map) => HLord(x, fac, map, () => new LordJob_AssaultColony(fac, canKidnap: true, canTimeoutOrFlee: true));

        private static Lord HLord(HX x, Faction fac, Map map, System.Func<LordJob> job)
        {
            var pawns = new List<Pawn>();
            for (int i = 0; i < 2; i++)
            {
                Pawn p = HFresh(x, fac);
                // At the map's edge, away from the colonists: a colonist who sees raiders starts to flee, and vanilla logs it when it finds
                // no threat.
                if (!CellFinder.TryFindRandomEdgeCellWith(c => c.Standable(map) && !c.Fogged(map), map, CellFinder.EdgeRoadChance_Ignore, out IntVec3 cell)) cell = map.Center;
                GenSpawn.Spawn(p, cell, map);
                pawns.Add(p);
            }
            Lord lord = LordMaker.MakeNewLord(fac, job(), map, pawns);
            x.lords.Add(lord);
            return lord;
        }

        private static List<ChoiceLetter_Ransom> HOffers(Pawn p) =>
            Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_Ransom>().Where(l => l.prisoner == p).ToList();

        private static int HOracle(HX x, Pawn p, float factor, float treasury)
        {
            float worth = p.MarketValue * 0.6f;
            if (Figures.Of(p) != null) worth *= 2.5f;
            if (x.f.leader == p) worth *= 5f;
            worth *= factor;
            return Mathf.RoundToInt(Mathf.Clamp(Mathf.Min(worth, treasury * 0.3f), 0f, 5000f) / 10f) * 10;
        }

        private static void HStrip(Pawn p)
        {
            p.apparel?.DestroyAll();
            p.equipment?.DestroyAllEquipment();
            p.inventory?.DestroyAll();
        }

        private static void HCase(HX x, string id, System.Action body)
        {
            HClean(x);
            try
            {
                body();
                hCases++;
            }
            catch (HSkip s)
            {
                hCases++;
                Log.Message($"{HT}{id}: SKIP ({s.Message})");
            }
            catch (System.Exception e)
            {
                problems.Add($"{id}: threw {e.GetType().Name}: {e.Message}");
                Log.Message($"{HT}{id}: threw {e}");
            }
            finally
            {
                try
                {
                    HRestoreKnobs(x);
                    HClean(x);
                }
                catch (System.Exception e)
                {
                    problems.Add($"{id}: clean-up threw {e.GetType().Name}: {e.Message}");
                }
            }
        }

        // ---- The cases ----

        private static void HostageChecks(LivingWorldComponent comp, Map map, Faction preferred)
        {
            HX x = HFixture(comp, map, preferred);
            if (x == null)
            {
                problems.Add("hostages: no faction with two reachable active towns");
                return;
            }
            Log.Message($"{HT}fixture: {x.f.Name} with {x.k.Label} (K) and {x.l.Label} (L), {x.fs.settlements.Count} towns");
            hRan = true;
            HashSet<Pawn> hostileBefore = HHostilePawns(map);
            Log.Message($"{HT}hostile pawns on the map before: {string.Join(", ", hostileBefore.Select(p => $"{p.LabelShort}/{p.Faction?.Name}/lord {p.GetLord()?.LordJob?.GetType().Name}"))}");
            try
            {
                HCase(x, "h1", () => H1(x));
                HCase(x, "h2", () => H2(x));
                HCase(x, "h3", () => H3(x));
                HCase(x, "h4", () => H4(x));
                HCase(x, "h5", () => H5(x));
                HCase(x, "h6", () => H6(x));
                HCase(x, "h7", () => H7(x));
                HCase(x, "h8", () => H8(x));
                HCase(x, "h9", () => H9(x));
                HCase(x, "h10", () => H10(x));
                HCase(x, "h11", () => H11(x));
                HCase(x, "h12", () => H12(x));
                HCase(x, "h13", () => H13(x));
                HCase(x, "h14", () => H14(x));
                HCase(x, "h15", () => H15(x));
                HCase(x, "h16", () => H16(x));
                HCase(x, "h17", () => H17(x));
                HCase(x, "h18", () => H18(x));
                HCase(x, "h19", () => H19(x));
                HCase(x, "h20", () => H20(x));
                HCase(x, "h20b", () => H20b(x));
                HCase(x, "h21", () => H21(x));
                HCase(x, "h22", () => H22(x));
                HCase(x, "h23", () => H23(x));
                HCase(x, "h24", () => H24(x));
                HCase(x, "h26", () => H26(x));
                HCase(x, "h27", () => H27(x));
                HCase(x, "h28", () => H28(x));
                HCase(x, "h29", () => H29(x));
                HCase(x, "h30", () => H30(x));
                HCase(x, "h31", () => H31(x));
                HCase(x, "h32", () => H32(x));
                HCase(x, "h33", () => H33(x));
            }
            finally
            {
                try
                {
                    HPerturb(x);
                }
                catch (System.Exception e)
                {
                    problems.Add($"hostages: the fixture's probe threw {e.GetType().Name}: {e.Message}");
                }
                HRestoreKnobs(x);
                try
                {
                    HClean(x, last: true);
                    HRestoreWorld(x);
                }
                catch (System.Exception e)
                {
                    problems.Add($"hostages: the fixture's restore threw {e.GetType().Name}: {e.Message}");
                    Log.Message($"{HT}restore threw {e}");
                }
            }
            try
            {
                HVerifyRestored(x, x.digest, "(seeded)");
            }
            finally
            {
                HUnseed(x);
            }
            // The world as it was before the seeds: the seeds are gone, the world's own incident is the same one.
            HVerifyRestored(x, x.bareDigest, "(after the seeds went)");
            HExpect("hostages", HQueue().Contains(x.worldIncident), "the world's own queued incident was taken out with the seeds");
            HQueue().Remove(x.worldIncident);
            foreach (Pawn p in HHostilePawns(map).Where(p => !hostileBefore.Contains(p)))
                problems.Add($"hostages: a case left {p.LabelShort} ({p.Faction?.Name}, {(p.IsPrisonerOfColony ? "prisoner" : "free")}, lord {p.GetLord()?.LordJob?.GetType().Name}) hostile on the map");
            Log.Message($"{HT}cases={hCases}/34 (h25 counts after the reload)");
        }

        /// <summary>h1: classify (pure).</summary>
        private static void H1(HX x)
        {
            Figure w = HWarlord(x, x.k);
            HExpect("h1", Hostages.Classify(w.pawn, x.f, x.k) == HostageKind.Warlord, "a warlord of the town is not a Warlord");
            Pawn r = HFresh(x);
            HLeader(x, r);
            HExpect("h1", Hostages.Classify(r, x.f, x.k) == HostageKind.Ruler, "the ruler is not a Ruler");
            Pawn parent = HFresh(x, gender: Gender.Male);
            r.SetFather(parent);
            HExpect("h1", Hostages.Classify(parent, x.f, x.k) == HostageKind.RulerKin, "the ruler's parent is not RulerKin");
            r.SetFather(null);
            HExpect("h1", Hostages.Classify(HFresh(x), x.f, x.k) == HostageKind.None, "a plain pawn is not None");
            HExpect("h1", Hostages.Classify(w.pawn, x.f, x.l) == HostageKind.None, "a warlord of K counts as a warlord of L");
            w.status = FigureStatus.Captured;
            HExpect("h1", Hostages.Classify(w.pawn, x.f, x.k) == HostageKind.Warlord, "a warlord whose figure is already Captured is not a Warlord");
            x.f.leader = null;
            HostageKind none = HostageKind.Unknown;
            try
            {
                none = Hostages.Classify(HFresh(x), x.f, x.k);
            }
            catch (System.Exception e)
            {
                problems.Add("h1: classify with no leader threw " + e.GetType().Name);
            }
            HExpect("h1", none == HostageKind.None, "with no leader a plain pawn is not None");
        }

        /// <summary>h2: capture.</summary>
        private static void H2(HX x)
        {
            Figure w = HWarlord(x, x.k);
            HExpect("h2", Hostages.Classify(w.pawn, x.f, x.k) == HostageKind.Warlord, "precondition: Classify is not Warlord");
            HCapture(x, w.pawn);
            PrisonerRecord r = Prisoners.RecordOf(w.pawn);
            if (r == null)
            {
                problems.Add("h2: no record");
                return;
            }
            HExpect("h2", r.lw_kind == HostageKind.Warlord, $"lw_kind {r.lw_kind}");
            HExpect("h2", Hostages.CountingFor(x.f) == r, "the warlord does not count");
            HExpect("h2", r.lw_since == HNow, $"lw_since {r.lw_since} (now {HNow})");
            HExpect("h2", Hostages.ShieldedHome(x.f) == x.k.ID, $"shielded home {Hostages.ShieldedHome(x.f)}");
            HExpect("h2", Hostages.CaptureMessageKey(r) == "LW_HostageTaken", $"capture message {Hostages.CaptureMessageKey(r)}");
        }

        /// <summary>h3: the shield.</summary>
        private static void H3(HX x)
        {
            Figure w = HWarlord(x, x.k);
            HCapture(x, w.pawn);
            x.kl.garrison = 1e6f;
            List<int> draws = HDraws(x, 20);
            HExpect("h3", Hostages.CountingFor(x.f)?.pawn == w.pawn, "precondition: the warlord does not count");
            HExpect("h3", draws.All(d => d != x.k.ID), $"a war band source was the shielded town {draws.Count(d => d == x.k.ID)} of 20 times");
            HExpect("h3", draws.All(d => d != -1), "a draw found no source");
        }

        /// <summary>h4 (guard): the shield never locks out.</summary>
        private static void H4(HX x)
        {
            Figure w = HWarlord(x, x.k);
            HCapture(x, w.pawn);
            foreach (CompSettlementLife s in x.fs.settlements)
                if (s != x.kl) s.initialized = false;
            List<int> draws = HDraws(x, 20);
            HExpect("h4", draws.All(d => d == x.k.ID), $"with no other town the source was not K: {string.Join(",", draws)}");
        }

        /// <summary>h5: the same draws as today when nothing is shielded; a filtered pick with one candidate draws nothing.</summary>
        private static void H5(HX x)
        {
            const int seed = 4711;
            Settlement a, b;
            int ra, rb;
            float repeat = Tuning.T.raidSourceRepeatFactor;
            Tuning.T.raidSourceRepeatFactor = 1f; // the raids this plan sent already do not weigh here
            Rand.PushState(seed);
            a = Bridge.PickSource(x.f, x.map.Tile, true);
            ra = Rand.Int;
            Rand.PopState();
            Rand.PushState(seed);
            b = Bridge.RaidSource(x.f, x.map.Tile);
            rb = Rand.Int;
            Rand.PopState();
            HExpect("h5", a == b && ra == rb, $"no hostage: RaidSource {b?.Label} vs PickSource {a?.Label}, next draw {rb} vs {ra}");
            Figure w = HWarlord(x, x.k);
            HCapture(x, w.pawn);
            LivingWorldMod.Stored.hostages = false;
            Rand.PushState(seed);
            a = Bridge.PickSource(x.f, x.map.Tile, true);
            ra = Rand.Int;
            Rand.PopState();
            Rand.PushState(seed);
            b = Bridge.RaidSource(x.f, x.map.Tile);
            rb = Rand.Int;
            Rand.PopState();
            LivingWorldMod.Stored.hostages = true;
            HExpect("h5", a == b && ra == rb, $"setting off: RaidSource {b?.Label} vs PickSource {a?.Label}, next draw {rb} vs {ra}");
            foreach (CompSettlementLife s in x.fs.settlements)
                if (s != x.kl && s != x.ll) s.initialized = false;
            Rand.PushState(seed);
            int expected = Rand.Int;
            Rand.PopState();
            Rand.PushState(seed);
            b = Bridge.RaidSource(x.f, x.map.Tile);
            rb = Rand.Int;
            Rand.PopState();
            HExpect("h5", b == x.l, $"shield with L the only other: source {b?.Label}");
            HExpect("h5", rb == expected, "the filtered pick with one candidate drew from the random stream");
            Tuning.T.raidSourceRepeatFactor = repeat;
        }

        /// <summary>h6: one hostage per faction counts.</summary>
        private static void H6(HX x)
        {
            Figure w = HWarlord(x, x.k);
            HCapture(x, w.pawn);
            Figure v = HWarlord(x, x.l);
            HCapture(x, v.pawn);
            PrisonerRecord rw = Prisoners.RecordOf(w.pawn), rv = Prisoners.RecordOf(v.pawn);
            if (rw == null || rv == null)
            {
                problems.Add("h6: no records");
                return;
            }
            HExpect("h6", Hostages.CountingFor(x.f) == rw, "the first warlord does not count");
            x.ll.garrison = 1e6f;
            List<int> draws = HDraws(x, 20);
            HExpect("h6", draws.Count(d => d == x.l.ID) >= 15, $"L was the source {draws.Count(d => d == x.l.ID)} of 20 times with only K shielded");
            rv.lw_kind = HostageKind.Ruler;
            HQueueRevenge(x, x.f, x.k, w.pawn.thingIDNumber, -1);
            x.comp.revenge.Add(new PendingRevenge { factionId = x.f.loadID, homeId = x.k.ID, fireTicks = HNow + GenDate.TicksPerDay * 6, lw_rescuePawn = w.pawn.thingIDNumber });
            Prisoners.DailyCheck(x.comp);
            HExpect("h6", Hostages.CountingFor(x.f) == rv, "the ruler does not count after the daily check");
            HExpect("h6", Hostages.ShieldedHome(x.f) == x.l.ID, $"shield {Hostages.ShieldedHome(x.f)}, L is {x.l.ID}");
            HExpect("h6", HRescues(x, w.pawn).Count == 0 && HQueuedRevenge(x.f) == 0, $"the displaced hostage's rescues stay ({HRescues(x, w.pawn).Count} entries, {HQueuedRevenge(x.f)} queued)");
            HExpect("h6", rw.lw_since == -1, $"the displaced hostage's lw_since {rw.lw_since}");
            draws = HDraws(x, 20);
            HExpect("h6", draws.All(d => d != x.l.ID), "L was still a source after the ruler displaced the warlord");
        }

        /// <summary>h7: which preferred sources are diverted (pure).</summary>
        private static void H7(HX x)
        {
            Figure w = HWarlord(x, x.k);
            HCapture(x, w.pawn);
            var rescue = new PendingRevenge { factionId = x.f.loadID, homeId = x.k.ID, queued = true, lw_rescuePawn = w.pawn.thingIDNumber };
            var feud = new PendingRevenge { factionId = x.f.loadID, homeId = x.k.ID, queued = true, figureId = 5 };
            var plain = new PendingRevenge { factionId = x.f.loadID, homeId = x.k.ID, queued = true };
            HExpect("h7", Hostages.ShieldedHome(x.f) == x.k.ID, "precondition: K is not shielded");
            HExpect("h7", !Hostages.Diverts(x.f, x.k, rescue), "the hostage's own rescue is diverted");
            HExpect("h7", !Hostages.Diverts(x.f, x.k, feud), "a feud's return is diverted");
            HExpect("h7", Hostages.Diverts(x.f, x.k, plain), "a plain revenge is not diverted");
            HExpect("h7", !Hostages.Diverts(x.f, x.k, null), "the test's preferred source is diverted");
            HExpect("h7", !Hostages.Diverts(x.f, x.l, plain), "a preferred source at another town is diverted");
        }

        /// <summary>h8: the real dispatch.</summary>
        private static void H8(HX x)
        {
            Figure w = HWarlord(x, x.k);
            HCapture(x, w.pawn);
            foreach (CompSettlementLife s in x.fs.settlements) s.garrison = 1000f;
            int maxTicks = Mathf.RoundToInt(LivingWorldMod.Settings.warBandMaxHours * GenDate.TicksPerHour) + 60;

            (bool sent, WorldParty band, IncidentParms parms) Dispatch(PendingRevenge q, bool revenge = true)
            {
                var raid = StorytellerUtility.DefaultParmsNow(IncidentCategoryDefOf.ThreatBig, x.map);
                raid.faction = x.f;
                raid.points = 500f;
                raid.raidArrivalMode = PawnsArrivalModeDefOf.EdgeWalkIn;
                raid.raidStrategy = RaidStrategyDefOf.ImmediateAttack;
                if (revenge) raid.questTag = Revenge.QuestTag;
                bool sent = Bridge.TryDispatchRaid(IncidentDefOf.RaidEnemy, raid);
                WorldParty band = WorldParty.All.FirstOrDefault(b => b.deferredParms == raid);
                if (band != null) x.bands.Add(band);
                return (sent, band, raid);
            }

            // Plain revenge queued at K.
            PendingRevenge plain = HQueueRevenge(x, x.f, x.k, -1, -1);
            float kBefore = x.kl.garrison;
            (bool sent, WorldParty band, IncidentParms parms) d = Dispatch(plain);
            if (!d.sent || d.band == null) problems.Add("h8: no war band set out for a plain revenge");
            else
            {
                CompSettlementLife src = (LivingWorldComponent.WorldObjectById(d.band.originId) as Settlement)?.GetComponent<CompSettlementLife>();
                HExpect("h8", d.band.originId != x.k.ID, "a plain revenge came from the shielded town");
                HExpect("h8", Mathf.Abs(x.kl.garrison - kBefore) < 0.01f, "the shielded town paid for a war band");
                HExpect("h8", src != null && src.garrison < 1000f - 0.5f, $"the source was not debited ({src?.garrison})");
                HExpect("h8", d.band.TicksToArrive() <= maxTicks, $"ETA {d.band.TicksToArrive()} > {maxTicks}");
                Figure lead = Figures.FindFor(d.band.originId, FigureRole.Warlord);
                bool dread = lead != null && lead.Available && lead.Renowned;
                Log.Message($"{HT}h8: plain revenge from {d.band.originName}, points 500 -> {d.parms.points:F0} (renowned source warlord {dread})");
                HExpect("h8", Mathf.Abs(d.parms.points - 500f) < 1f || dread && Mathf.Abs(d.parms.points - 500f * Careers.DreadWarlordPoints / Revenge.PointsFactor) < 1f, $"points {d.parms.points}");
            }
            HExpect("h8", !x.comp.revenge.Contains(plain), "the queued entry is still there after the dispatch");
            HClean(x);
            w = HWarlord(x, x.k);
            HCapture(x, w.pawn);
            foreach (CompSettlementLife s in x.fs.settlements) s.garrison = 1000f;

            HQueueRevenge(x, x.f, x.k, w.pawn.thingIDNumber, -1);
            d = Dispatch(null);
            if (!d.sent || d.band == null) problems.Add("h8: no war band set out for the rescue");
            else
            {
                HExpect("h8", d.band.originId == x.k.ID, "the rescue did not come from K");
                HExpect("h8", Revenge.TakeRescue(d.parms) == w.pawn.thingIDNumber, "the band lost its hostage");
                string intro = "LW_HostageRescueIntro".Translate(x.f.NameColored, (Prisoners.RecordOf(w.pawn)?.name ?? w.pawn.Name.ToStringShort).Named("NAME"), x.k.Label.Named("ORIGIN")).Resolve();
                Letter last = Find.LetterStack.LettersListForReading.LastOrDefault();
                HExpect("h8", (last as ChoiceLetter)?.Text.Resolve().Contains(intro) == true, $"the rescue's letter lacks its intro: {(last as ChoiceLetter)?.Text.Resolve()}");
            }
            HExpect("h8", x.comp.revenge.All(e => e.factionId != x.f.loadID || !e.queued), "the rescue's entry is still queued");
            foreach (WorldParty b in x.bands.ToList()) b.Disband();
            x.bands.Clear();
            foreach (CompSettlementLife s in x.fs.settlements) s.garrison = 1000f;

            HQueueRevenge(x, x.f, x.k, -1, -1);
            d = Dispatch(null);
            HExpect("h8", d.sent && d.band != null && d.band.originId != x.k.ID, "a later plain revenge came from K");
            foreach (WorldParty b in x.bands.ToList()) b.Disband();
            x.bands.Clear();

            Figure avenger = HWarlord(x, x.k); // only an avenger who can ride brings a feud's return
            (avenger.nemesis, avenger.nemesisName, avenger.avenges) = (x.map.mapPawns.FreeColonists[0], "a colonist", "the fallen");
            HQueueRevenge(x, x.f, x.k, -1, avenger.id);
            d = Dispatch(null);
            HExpect("h8", d.sent && d.band != null && d.band.originId == x.k.ID, "a feud's return did not come from K");
            foreach (WorldParty b in x.bands.ToList()) b.Disband();
            x.bands.Clear();
            (avenger.nemesis, avenger.avenges) = (null, null);

            foreach (CompSettlementLife s in x.fs.settlements)
                if (s != x.kl) s.initialized = false;
            HQueueRevenge(x, x.f, x.k, -1, -1);
            d = Dispatch(null);
            HExpect("h8", d.sent && d.band != null && d.band.originId == x.k.ID, "with no other town a revenge did not come from K");

            HClean(x);
            Figure lead2 = HWarlord(x, x.l);
            lead2.visits = Careers.DreadRaids;
            foreach (CompSettlementLife s in x.fs.settlements) s.garrison = 1000f;
            // L may have warlords of the world's own, and one with an open feud would lead before this one: they stand aside for the two dispatches.
            List<Figure> aside = x.comp.figures.Where(g => g != lead2 && g.role == FigureRole.Warlord && g.homeId == x.l.ID).ToList();
            x.comp.figures.RemoveAll(aside.Contains);
            Figures.ResetCache();
            Bridge.PreferredSource[x.f.loadID] = x.l.ID;
            d = Dispatch(null);
            HExpect("h8", d.sent && d.band != null && d.band.originId == x.l.ID, "the test's preferred source (L, renowned) did not send the revenge");
            HExpect("h8", Mathf.Abs(d.parms.points - 500f * Careers.DreadWarlordPoints / Revenge.PointsFactor) < 1f, $"a renowned source's revenge: points {d.parms.points}, expected {500f * Careers.DreadWarlordPoints / Revenge.PointsFactor}");
            foreach (WorldParty b in x.bands.ToList()) b.Disband();
            x.bands.Clear();
            foreach (CompSettlementLife s in x.fs.settlements) s.garrison = 1000f;
            Bridge.PreferredSource[x.f.loadID] = x.l.ID;
            d = Dispatch(null, revenge: false);
            HExpect("h8", d.sent && d.band != null && d.band.originId == x.l.ID, "the test's preferred source (L, renowned) did not send the raid");
            HExpect("h8", Mathf.Abs(d.parms.points - 500f * Careers.DreadWarlordPoints) < 1f, $"a renowned source's raid: points {d.parms.points}, expected {500f * Careers.DreadWarlordPoints}");
            Bridge.PreferredSource.Remove(x.f.loadID);
            Log.Message($"{HT}h8: {aside.Count} other warlords of {x.l.Label} stood aside, {aside.Count(g => g.FeudOpen)} with a feud");
            x.comp.figures.AddRange(aside);
            Figures.ResetCache();

            HClean(x);
            w = HWarlord(x, x.k);
            HCapture(x, w.pawn);
            foreach (CompSettlementLife s in x.fs.settlements)
            {
                s.garrison = 1000f;
                s.initialized = false;
            }
            PendingRevenge failed = HQueueRevenge(x, x.f, x.k, w.pawn.thingIDNumber, -1);
            failed.homeId = -1;
            d = Dispatch(null);
            HExpect("h8", !d.sent && d.band == null, "a dispatch with no town to send it set out");
            HExpect("h8", x.comp.revenge.Contains(failed) && failed.queued && failed.lw_rescuePawn == w.pawn.thingIDNumber, "a failed dispatch lost the queued entry");
            HExpect("h8", HQueuedRevenge(x.f) == 1, $"a failed dispatch left {HQueuedRevenge(x.f)} raids queued");
            w.pawn.guest.SetGuestStatus(null);
            HAway(w.pawn);
            Prisoners.DailyCheck(x.comp);
            HExpect("h8", !x.comp.revenge.Contains(failed) && HQueuedRevenge(x.f) == 0, $"a released hostage's failed rescue stays ({(x.comp.revenge.Contains(failed) ? "entry" : "no entry")}, {HQueuedRevenge(x.f)} queued)");
            LivingWorldMod.Settings.raidsAsWarBands = true;
            PendingRevenge again = HQueueRevenge(x, x.f, x.k, -1, -1);
            again.homeId = -1;
            d = Dispatch(null);
            HExpect("h8", !d.sent && x.comp.revenge.Contains(again), "a second failed dispatch lost its entry");
            HExpect("h8", HRunRaid(x, d.parms), "the worker did not run the raid vanilla's way after the failed dispatch");
            HExpect("h8", !x.comp.revenge.Contains(again), "the entry of a raid vanilla ran after a failed dispatch stays");
            HClean(x);

            LivingWorldMod.Settings.raidsAsWarBands = false;
            PendingRevenge offEntry = HQueueRevenge(x, x.f, x.k, -1, -1);
            HExpect("h8", HRunRaid(x, HRaidParms(x)), "with war bands off the worker did not run the raid");
            HExpect("h8", !x.comp.revenge.Contains(offEntry), "with war bands off the entry of a raid vanilla ran stays");
            HClean(x);

            LivingWorldMod.Settings.raidsAsWarBands = false;
            HStance(x.f, false);
            PendingRevenge asked = HQueueRevenge(x, x.f, x.k, -1, -1);
            bool ranAtPeace = HRunRaid(x, HRaidParms(x));
            HExpect("h8", x.comp.revenge.Contains(asked) == !ranAtPeace, $"a vendetta of a faction at peace: raid ran {ranAtPeace}, entry {(x.comp.revenge.Contains(asked) ? "kept" : "spent")}");
            HClean(x);

            LivingWorldMod.Settings.raidsAsWarBands = false;
            HStance(x.f, false);
            Faction other = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(y => y != x.f && !y.IsPlayer && !y.defeated && FactionState.IsSimulated(y) && x.comp.StateFor(y)?.settlements.Count > 0);
            PendingRevenge otherEntry = other == null ? null : HQueueRevenge(x, other, x.comp.StateFor(other).settlements[0].Settlement, -1, -1);
            PendingRevenge retried = null;
            QueuedIncident retriedIncident = HQueueNew(() => retried = HQueueRevenge(x, x.f, x.k, -1, -1));
            // A retry must not keep a strategy picked for another faction: leave it for the attempt to resolve.
            IncidentParms queuedParms = HArrivable(retriedIncident, pinStrategy: false);
            float queuedPoints = queuedParms.points;
            bool failedOnce = true;
            HFailingArrival(() => failedOnce = HRunRaid(x, queuedParms));
            HExpect("h8", !failedOnce, "precondition: the rigged raid ran");
            HExpect("h8", queuedParms.faction == x.f, $"a failed attempt left the queued vendetta of {x.f.Name} naming {queuedParms.faction?.Name ?? "no faction"}");
            HExpect("h8", queuedParms.raidStrategy == null && queuedParms.raidArrivalMode == PawnsArrivalModeDefOf.EdgeWalkIn && queuedParms.points == queuedPoints,
                $"a failed attempt left what it resolved for {queuedParms.faction?.Name}: strategy {queuedParms.raidStrategy?.defName ?? "none"}, arrival {queuedParms.raidArrivalMode?.defName ?? "none"}, points {queuedParms.points} (queued {queuedPoints})");
            HExpect("h8", x.comp.revenge.Contains(retried) && HQueue().Contains(retriedIncident), "a failed attempt lost the entry or the queued raid");
            bool ranAgain = HRunRaid(x, queuedParms);
            HExpect("h8", x.comp.revenge.Contains(retried) == !ranAgain, $"the retry of a failed vendetta: raid ran {ranAgain}, entry of {x.f.Name} {(x.comp.revenge.Contains(retried) ? "kept" : "spent")}");
            HExpect("h8", otherEntry == null || x.comp.revenge.Contains(otherEntry), "the retry of a failed vendetta spent another faction's entry");
            HClean(x);

            LivingWorldMod.Settings.raidsAsWarBands = false;
            Figure held = HWarlord(x, x.k);
            HCapture(x, held.pawn);
            HStance(x.f, false);
            PendingRevenge rescue = null;
            QueuedIncident rescueIncident = HQueueNew(() => rescue = HQueueRevenge(x, x.f, x.k, held.pawn.thingIDNumber, -1));
            IncidentParms rescueParms = HArrivable(rescueIncident);
            HFailingArrival(() => HRunRaid(x, rescueParms));
            HExpect("h8", HQueue().Contains(rescueIncident) && x.comp.revenge.Contains(rescue), "a failed attempt lost the rescue's entry or queued raid");
            held.pawn.guest.SetGuestStatus(null);
            HAway(held.pawn);
            Prisoners.DailyCheck(x.comp);
            HExpect("h8", !x.comp.revenge.Contains(rescue) && !HQueue().Contains(rescueIncident), $"a released hostage's rescue stays after a failed attempt ({(x.comp.revenge.Contains(rescue) ? "entry" : "no entry")}, {(HQueue().Contains(rescueIncident) ? "raid queued, naming " + (rescueParms.faction?.Name ?? "no faction") : "raid gone")})");

            LivingWorldMod.Settings.raidsAsWarBands = true;
            // A vendetta's band arrives for a faction at war; the rescue case above left x.f at peace, and a raid of a faction at peace
            // takes vanilla's random faction pick, whose combat group can come out empty. At war the worker keeps the faction asked for.
            HStance(x.f, true);
            PendingRevenge next = HQueueRevenge(x, x.f, x.k, -1, -1);
            IncidentParms arrival = HRaidParms(x);
            bool ranNow = HRunRaid(x, arrival, now: true);
            if (!ranNow)
            {
                // A genuine refusal names the step that failed: an invalid spawn center (no arrival spot), or points adjusted
                // past a valid spawn center (the resolved faction's group came out empty).
                Log.Message($"{HT}h8: the war band's arrival was refused (faction {arrival.faction?.Name ?? "none"}, spawn center {arrival.spawnCenter}, points {arrival.points:F0}); " +
                    "trying once more");
                ranNow = HRunRaid(x, HRaidParms(x), now: true);
            }
            HExpect("h8", ranNow, "the war band's arrival did not run the raid");
            HExpect("h8", x.comp.revenge.Contains(next), "the war band's arrival spent the entry of a vendetta queued meanwhile");
            HExpect("h8", HRunRaid(x, HRaidParms(x, revenge: false)), "the worker did not run a plain raid");
            HExpect("h8", x.comp.revenge.Contains(next), "a plain raid spent a vendetta's entry");
        }

        /// <summary>The queued incident's own parms, with the arrival and strategy a raid would have resolved (so a rigged arrival fails
        /// the same way every time).</summary>
        private static IncidentParms HArrivable(QueuedIncident q, bool pinStrategy = true)
        {
            IncidentParms parms = q.FiringIncident.parms;
            parms.raidArrivalMode = PawnsArrivalModeDefOf.EdgeWalkIn;
            parms.raidStrategy = pinStrategy ? RaidStrategyDefOf.ImmediateAttack : null;
            return parms;
        }

        /// <summary>While <paramref name="body"/> runs, no raid arriving on foot finds a place to arrive (vanilla's own failure: the worker
        /// has resolved the raid's faction by then).</summary>
        private static void HFailingArrival(System.Action body)
        {
            var harmony = new Harmony(LivingWorldStartup.HarmonyId + ".hostagesrig");
            System.Reflection.MethodBase original = AccessTools.Method(typeof(PawnsArrivalModeWorker_EdgeWalkIn), nameof(PawnsArrivalModeWorker.TryResolveRaidSpawnCenter));
            harmony.Patch(original, prefix: new HarmonyMethod(typeof(PrisonerChecks), nameof(HNoSpawnCenter)));
            try
            {
                body();
            }
            finally
            {
                harmony.Unpatch(original, HarmonyPatchType.Prefix, harmony.Id);
            }
        }

        private static bool HNoSpawnCenter(ref bool __result)
        {
            __result = false;
            return false;
        }

        private static IncidentParms HRaidParms(HX x, bool revenge = true)
        {
            IncidentParms raid = StorytellerUtility.DefaultParmsNow(IncidentCategoryDefOf.ThreatBig, x.map);
            raid.faction = x.f;
            raid.points = 300f;
            raid.raidArrivalMode = PawnsArrivalModeDefOf.EdgeWalkIn;
            raid.raidStrategy = RaidStrategyDefOf.ImmediateAttack;
            if (revenge) raid.questTag = Revenge.QuestTag;
            return raid;
        }

        private static readonly System.Reflection.MethodInfo HWorkerMethod = AccessTools.Method(typeof(IncidentWorker_RaidEnemy_LW), "TryExecuteWorker", new[] { typeof(IncidentParms) });

        /// <summary>The raid worker as the storyteller runs it (its TryExecuteWorker; <paramref name="now"/>: as the war band's arrival
        /// does); the lords and war bands it makes are the case's to clean up.</summary>
        private static bool HRunRaid(HX x, IncidentParms parms, bool now = false)
        {
            if (IncidentDefOf.RaidEnemy.Worker is not IncidentWorker_RaidEnemy_LW worker) throw new HSkip("RaidEnemy's worker is not the mod's");
            var before = new HashSet<Lord>(x.map.lordManager.lords);
            var partiesBefore = new HashSet<WorldParty>(WorldParty.All);
            try
            {
                return now ? worker.ExecuteNow(parms) : (bool)HWorkerMethod.Invoke(worker, new object[] { parms });
            }
            finally
            {
                x.lords.AddRange(x.map.lordManager.lords.Where(l => !before.Contains(l)));
                x.bands.AddRange(WorldParty.All.Where(b => !partiesBefore.Contains(b))); // a war band set out instead of the raid
            }
        }

        /// <summary>h9: the renewing offer.</summary>
        private static void H9(HX x)
        {
            Figure w = HWarlord(x, x.k);
            HStrip(w.pawn);
            float worth = w.pawn.MarketValue * 0.6f * 2.5f;
            x.fs.treasury = worth * 10f + 1000f;
            HCapture(x, w.pawn);
            PrisonerRecord r = Prisoners.RecordOf(w.pawn);
            if (r == null)
            {
                problems.Add("h9: no record");
                return;
            }
            int now = HNow;
            HExpect("h9", HOracle(x, w.pawn, 1.25f, x.fs.treasury) > HOracle(x, w.pawn, 1f, x.fs.treasury), "precondition: the second offer would not be higher than the first");
            Prisoners.TestOfferNow = true;
            Prisoners.DailyCheck(x.comp);
            Prisoners.TestOfferNow = false;
            List<ChoiceLetter_Ransom> offers = HOffers(w.pawn);
            HExpect("h9", offers.Count == 1, $"{offers.Count} offers after the first daily check");
            int first = offers.Count > 0 ? offers[0].amount : 0;
            HExpect("h9", first == HOracle(x, w.pawn, 1f, x.fs.treasury), $"first offer {first}, expected {HOracle(x, w.pawn, 1f, x.fs.treasury)}");
            bool capped = PlayerDiplomacy.PeaceCapped(x.f);
            HExpect("h9", offers.Count > 0 && offers[0].peace == !capped, $"peace flag {offers.FirstOrDefault()?.peace} (capped {capped})");
            HExpect("h9", r.lw_offers == 1, $"lw_offers {r.lw_offers}");
            HExpect("h9", r.lw_nextOffer == now + GenDate.TicksPerDay * Tuning.T.hostageOfferDays, $"lw_nextOffer {r.lw_nextOffer}, expected {now + GenDate.TicksPerDay * Tuning.T.hostageOfferDays}");
            Prisoners.DailyCheck(x.comp);
            HExpect("h9", HOffers(w.pawn).Count == 1, "an offer was made before the next one was due");
            r.lw_nextOffer = now;
            Prisoners.DailyCheck(x.comp);
            offers = HOffers(w.pawn);
            int second = offers.Count > 1 ? offers[1].amount : 0;
            HExpect("h9", offers.Count == 2 && second == HOracle(x, w.pawn, 1.25f, x.fs.treasury) && second > first, $"second offer {second} (expected {HOracle(x, w.pawn, 1.25f, x.fs.treasury)}, first {first}, {offers.Count} letters)");
            // The treasury's cap lies between the worth and 1.25 times it: the factor acts before the caps.
            x.fs.treasury = worth * 3.75f;
            r.lw_nextOffer = now;
            Prisoners.DailyCheck(x.comp);
            offers = HOffers(w.pawn);
            int third = offers.Count > 2 ? offers[2].amount : 0;
            int expected = HOracle(x, w.pawn, 1.5f, x.fs.treasury);
            HExpect("h9", r.lw_nextOffer == now + 30 * GenDate.TicksPerDay, "a capped offer did not wait thirty days");
            HExpect("h9", offers.Count == 3 && third == expected, $"third offer {third}, expected {expected} (the treasury cap)");
            HStance(x.f, false);
            r.lw_nextOffer = now;
            Prisoners.DailyCheck(x.comp);
            HExpect("h9", HOffers(w.pawn).Count == 3, "an offer was renewed at peace");
            HStance(x.f, true);
            Pawn n = HFresh(x);
            HCapture(x, n);
            Prisoners.TestOfferNow = true;
            Prisoners.DailyCheck(x.comp);
            Prisoners.TestOfferNow = false;
            PrisonerRecord rn = Prisoners.RecordOf(n);
            if (rn != null) rn.lw_nextOffer = HNow;
            Prisoners.DailyCheck(x.comp);
            HExpect("h9", HOffers(n).Count == 1, $"a plain prisoner was offered for {HOffers(n).Count} times (once expected)");
        }

        /// <summary>h10: the letter's guards.</summary>
        private static void H10(HX x)
        {
            Figure w = HWarlord(x, x.k);
            HStrip(w.pawn);
            x.fs.treasury = 1e6f;
            HCapture(x, w.pawn);
            PrisonerRecord r = Prisoners.RecordOf(w.pawn);
            if (r == null)
            {
                problems.Add("h10: no record");
                return;
            }
            string AcceptLabel(int amount) => "LW_RansomAccept".Translate(amount).Resolve();
            if (PlayerDiplomacy.PeaceCapped(x.f)) throw new HSkip("peace is capped for this faction");

            x.fs.treasury = 0f;
            Prisoners.TestOfferNow = true;
            Prisoners.DailyCheck(x.comp);
            Prisoners.TestOfferNow = false;
            ChoiceLetter_Ransom noSilver = HOffers(w.pawn).FirstOrDefault();
            if (noSilver == null) problems.Add("h10: no letter for a ransom under 50 with peace on offer");
            else
            {
                List<DiaOption> options = noSilver.Choices.ToList();
                HExpect("h10", noSilver.amount == 0 && noSilver.peace, $"amount {noSilver.amount}, peace {noSilver.peace}");
                HExpect("h10", !options.Any(o => HText(o) == AcceptLabel(0)), "an accept option for no silver");
            }
            if (noSilver != null) Find.LetterStack.RemoveLetter(noSilver);
            r.offered = false;
            r.lw_offers = 0;
            r.lw_nextOffer = -1;
            x.fs.treasury = 1e6f;
            Prisoners.TestOfferNow = true;
            Prisoners.DailyCheck(x.comp);
            Prisoners.TestOfferNow = false;
            ChoiceLetter_Ransom offer = HOffers(w.pawn).FirstOrDefault();
            if (offer == null)
            {
                problems.Add("h10: no letter");
                return;
            }
            string peaceLabel = "LW_HostagePeaceAccept".Translate(r.name).Resolve();

            var difficulty = Find.Storyteller.difficulty;
            var prior = (LivingWorldMod.Stored.worldDanger, difficulty.allowBigThreats);
            var pending = new PendingRevenge { factionId = x.f.loadID, lw_rescuePawn = w.pawn.thingIDNumber };
            x.comp.revenge.Add(pending);
            try
            {
                foreach (var (danger, threats) in new[] { (WorldDanger.Standard, true), (WorldDanger.AsVanilla, true), (WorldDanger.Standard, false) })
                {
                    (LivingWorldMod.Stored.worldDanger, difficulty.allowBigThreats) = (danger, threats);
                    bool expected = danger == WorldDanger.Standard && threats;
                    offer.RefreshWarning();
                    Matter matter = OpenMatters.Build(HNow).Single(m => m.kind == MatterKind.Hostage && m.sortId == w.pawn.thingIDNumber);
                    HExpect("h10", matter.urgent == expected && (matter.due != null) == expected
                        && offer.Text.Resolve().Contains("plans to send a war band") == expected && offer.Choices.Count() == 4
                        && !offer.Text.Resolve().Contains("any day") && matter.due?.Contains("any day") != true,
                        $"rescue warning or choices with danger {danger}, big threats {threats}");
                }
            }
            finally
            {
                x.comp.revenge.Remove(pending);
                (LivingWorldMod.Stored.worldDanger, difficulty.allowBigThreats) = prior;
            }
            if (Hostages.EarliestRescueTick(r) >= 0)
            {
                offer.RefreshWarning();
                HExpect("h10", offer.Text.Resolve().Contains("at the earliest"), "the letter does not say when a rescue can come at the earliest");
            }

            int amount = offer.amount, captured = offer.captured;
            offer.captured = r.capturedTick + 1;
            List<DiaOption> other = offer.Choices.ToList();
            DiaOption oAccept = other.FirstOrDefault(o => HText(o) == AcceptLabel(amount));
            DiaOption oPeace = other.FirstOrDefault(o => HText(o) == peaceLabel);
            HExpect("h10", oAccept != null && oAccept.disabled && oPeace != null && oPeace.disabled, "a letter of another captivity is not disabled");
            offer.captured = captured;

            int before = x.comp.prisoners.Count;
            Caravan car = HCaravan(x, w.pawn);
            List<DiaOption> away = offer.Choices.ToList();
            oAccept = away.FirstOrDefault(o => HText(o) == AcceptLabel(amount));
            oPeace = away.FirstOrDefault(o => HText(o) == peaceLabel);
            string notHere = "LW_RansomNotHere".Translate().Resolve();
            HExpect("h10", oAccept != null && oAccept.disabled && oAccept.disabledReason == notHere && oPeace != null && oPeace.disabled && oPeace.disabledReason == notHere,
                $"in a caravan: accept '{oAccept?.disabledReason}', peace '{oPeace?.disabledReason}'");
            Hostages.AcceptPeace(w.pawn, captured);
            HExpect("h10", x.f.HostileTo(Faction.OfPlayer) && Prisoners.RecordOf(w.pawn) != null, "a peace accepted for a hostage in a caravan went through");
            HExpect("h10", x.comp.prisoners.Count == before, "records changed with the hostage in a caravan");
            RoadChecks.DisposeCaravan(car);
            x.caravans.Clear();
            // DisposeCaravan destroyed the pawn: a new one.
            x.comp.prisoners.RemoveAll(rec => rec.factionId == x.f.loadID);
            Find.LetterStack.RemoveLetter(offer);

            // A higher-ranked hostage: the warlord's peace is disabled.
            Figure w2 = HWarlord(x, x.k);
            HStrip(w2.pawn);
            HCapture(x, w2.pawn);
            PrisonerRecord r2 = Prisoners.RecordOf(w2.pawn);
            Prisoners.TestOfferNow = true;
            Prisoners.DailyCheck(x.comp);
            Prisoners.TestOfferNow = false;
            ChoiceLetter_Ransom o2 = HOffers(w2.pawn).FirstOrDefault();
            Pawn ruler = HFresh(x);
            HLeader(x, ruler);
            HCapture(x, ruler);
            if (o2 == null || r2 == null) problems.Add("h10: no letter for the second warlord");
            else
            {
                string name2 = r2.name;
                DiaOption peace2 = o2.Choices.FirstOrDefault(o => HText(o) == "LW_HostagePeaceAccept".Translate(name2).Resolve());
                HExpect("h10", peace2 != null && peace2.disabled && peace2.disabledReason == "LW_HostagePeaceNotCounting".Translate().Resolve(),
                    $"another hostage counts: peace option {(peace2 == null ? "missing" : peace2.disabled ? peace2.disabledReason : "enabled")}");
                // Accepting the ransom twice pays once.
                Pawn plain = HFresh(x);
                HCapture(x, plain);
                Prisoners.RecordOf(plain).lw_kind = HostageKind.None;
                int silver = Demands.ColonySilver(x.map);
                Prisoners.AcceptRansom(plain, 100, Prisoners.RecordOf(plain).capturedTick);
                HomewardChecks.Abandon(plain); // the ransomed walk home is the homeward plan's; the fixture wants the world as it left it
                int once = Demands.ColonySilver(x.map);
                Prisoners.AcceptRansom(plain, 100, -1);
                HExpect("h10", once == silver + 100 && Demands.ColonySilver(x.map) == once, $"silver {silver} -> {once} -> {Demands.ColonySilver(x.map)} for two acceptances of 100");
            }

            HClean(x);
            Figure w3 = HWarlord(x, x.k);
            HStrip(w3.pawn);
            HCapture(x, w3.pawn);
            PrisonerRecord r3 = Prisoners.RecordOf(w3.pawn);
            Faction third = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(y => y != x.f && !y.IsPlayer && !y.defeated && !y.Hidden && y.def.humanlikeFaction);
            if (r3 == null || third == null) throw new HSkip("no third faction");
            float garrison = x.kl.garrison;
            x.k.SetFaction(third);
            try
            {
                Prisoners.AcceptRansom(w3.pawn, 50, r3.capturedTick);
                HomewardChecks.Abandon(w3.pawn);
            }
            finally
            {
                x.k.SetFaction(x.f);
            }
            HExpect("h10", Mathf.Abs(x.kl.garrison - garrison) < 0.01f, $"the garrison of a town in other hands rose by {x.kl.garrison - garrison}");
        }

        /// <summary>h29: the hostage's town is in other hands: the offer comes from the nearest town their people have left, and is paid once;
        /// a people without a town makes none.</summary>
        private static void H29(HX x)
        {
            Figure w = HWarlord(x, x.k);
            HStrip(w.pawn);
            x.fs.treasury = 20000f;
            HCapture(x, w.pawn);
            PrisonerRecord r = Prisoners.RecordOf(w.pawn);
            Faction third = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(y => y != x.f && !y.IsPlayer && !y.defeated && !y.Hidden && y.def.humanlikeFaction);
            if (r == null || Hostages.CountingFor(x.f) != r) { problems.Add("h29: the warlord does not count"); return; }
            if (third == null) throw new HSkip("no third faction");
            x.k.SetFaction(third);
            try
            {
                Prisoners.TestOfferNow = true;
                foreach ((CompSettlementLife life, float _, bool _) in x.towns) life.initialized = false;
                Prisoners.DailyCheck(x.comp);
                HExpect("h29", HOffers(w.pawn).Count == 0 && !r.offered, "an offer came although their people have no active town");
                foreach ((CompSettlementLife life, float _, bool init) in x.towns) life.initialized = init;
                // The nearest of them is not settled in yet: the next one asks.
                List<Settlement> open = x.towns.Select(t => t.life).Where(s => s.Active && s.Settlement.Faction == x.f && !Sickness.Shut(s) && Territory.LayerOf(s.Settlement.Tile) == Territory.LayerOf(x.map.Tile))
                    .Select(s => s.Settlement).OrderBy(s => Find.WorldGrid.ApproxDistanceInTiles(s.Tile, x.map.Tile)).ToList();
                CompSettlementLife nearest = null;
                if (open.Count > 1)
                {
                    nearest = open[0].GetComponent<CompSettlementLife>();
                    nearest.initialized = false;
                    open.RemoveAt(0);
                }
                Settlement other = open.FirstOrDefault();
                Prisoners.DailyCheck(x.comp);
                List<ChoiceLetter_Ransom> offers = HOffers(w.pawn);
                if (other == null || offers.Count != 1) { problems.Add($"h29: {offers.Count} offers after the town fell, expected one from {other?.Label ?? "no town"}"); return; }
                ChoiceLetter_Ransom offer = offers[0];
                string text = offer.Text.Resolve().StripTags();
                HExpect("h29", text.Contains($"A messenger from {other.Label} "), $"the offer does not come from {other.Label}: {text}");
                HExpect("h29", offer.amount > 0, "the offer has no silver");
                CompSettlementLife payer = other.GetComponent<CompSettlementLife>();
                // The nearest one could ask by now; the letter that lies there keeps its town.
                if (nearest != null) nearest.initialized = true;
                HExpect("h29", nearest == null || Prisoners.RansomTown(r, x.f) == nearest.Settlement, "the nearest town does not count once it is settled in");
                offer.RefreshWarning();
                HExpect("h29", offer.Text.Resolve().StripTags().Contains($"A messenger from {other.Label} "), $"the open letter changes its town: {offer.Text.Resolve().StripTags()}");
                int silver = Demands.ColonySilver(x.map), amount = offer.amount;
                float treasury = x.fs.treasury, garrison = payer.garrison;
                System.Action accept = offer.Choices.First().action;
                accept();
                accept();
                HExpect("h29", Demands.ColonySilver(x.map) == silver + amount && x.fs.treasury == treasury - amount,
                    $"two clicks paid {Demands.ColonySilver(x.map) - silver} silver from a treasury {treasury} -> {x.fs.treasury}, expected {amount} once");
                HomewardChecks.Walk(w.pawn); // they walk to the town that paid: its garrison grows when they arrive
                HExpect("h29", !w.pawn.IsPrisonerOfColony && Prisoners.RecordOf(w.pawn) == null && Mathf.Abs(payer.garrison - garrison - 10f) < 0.01f,
                    $"the hostage did not go to {other.Label} (garrison {garrison} -> {payer.garrison})");
            }
            finally
            {
                foreach ((CompSettlementLife life, float _, bool init) in x.towns) life.initialized = init;
                x.k.SetFaction(x.f);
            }
        }

        /// <summary>h31: nobody under eighteen is a hostage or asked for, whoever they are, also in a save from before the kinds; their record stays, the Chronicle
        /// tells the capture once, and at eighteen whole years their people ask as for anyone. Who was a hostage in an older save stays one.</summary>
        private static void H31(HX x)
        {
            bool Told(Pawn p) => AccessTools.StaticFieldRefAccess<List<Message>>(typeof(Messages), "liveMessages").Any(m => m.lookTargets?.targets?.Any(t => t.Thing == p) == true);
            x.fs.treasury = 20000f;
            Pawn warlord = HWarlord(x, x.k, 15f).pawn, plain = HFresh(x, age: 15f), child = HFresh(x, age: 15f), ruler = HFresh(x, gender: Gender.Male);
            HLeader(x, ruler);
            child.SetFather(ruler);
            HExpect("h31", child.GetRelations(ruler).Contains(PawnRelationDefOf.Parent), "precondition: the ruler's child is no kin of theirs");
            Prisoners.TestOfferNow = true;
            foreach ((string who, Pawn p) in new[] { ("a warlord", warlord), ("a raider", plain), ("the ruler's child", child) })
            {
                HStrip(p);
                int written = x.comp.chronicle.Count;
                HCapture(x, p);
                List<ChronicleEntry> told = x.comp.chronicle.entries.Skip(written).Where(e => e.def == LWChronicleDefOf.LW_FigureCaptured || e.def == LWChronicleDefOf.LW_PrisonerTaken).ToList();
                HExpect("h31", told.Count == 1 && told[0].def == (Figures.Of(p) != null ? LWChronicleDefOf.LW_FigureCaptured : LWChronicleDefOf.LW_PrisonerTaken)
                    && !told[0].text.Contains("ransom"), $"{who} of fifteen: the Chronicle says '{string.Join(" | ", told.Select(e => e.text))}'");
                PrisonerRecord r = Prisoners.RecordOf(p);
                if (r == null)
                {
                    problems.Add($"h31: {who} of fifteen has no record");
                    continue;
                }
                HExpect("h31", r.lw_kind == HostageKind.None && Hostages.CountingFor(x.f) != r, $"{who} of fifteen is a hostage ({r.lw_kind})");
                HExpect("h31", !Told(p), $"{who} of fifteen: a message speaks of what they are worth");
                Prisoners.DailyCheck(x.comp);
                HExpect("h31", HOffers(p).Count == 0 && !r.offered && Prisoners.RecordOf(p) == r, $"{who} of fifteen: {HOffers(p).Count} offers, asked for {r.offered}");
                // The same record from a save without the kinds.
                r.lw_kind = HostageKind.Unknown;
                Prisoners.DailyCheck(x.comp);
                HExpect("h31", HOffers(p).Count == 0 && !r.offered && r.lw_kind == HostageKind.None, $"{who} of fifteen from an older save: {HOffers(p).Count} offers, kind {r.lw_kind}");
                r.offered = false; // each check for itself
            }
            // Grown up in the cell: a tick before the birthday the game's rounded number already says eighteen.
            plain.ageTracker.AgeBiologicalTicks = 18L * GenDate.TicksPerYear - 1;
            Prisoners.DailyCheck(x.comp);
            HExpect("h31", Prisoners.RecordOf(plain) is { offered: false }, "a raider was asked for before they were eighteen");
            plain.ageTracker.AgeBiologicalTicks = 18L * GenDate.TicksPerYear;
            Prisoners.DailyCheck(x.comp);
            HExpect("h31", Prisoners.RecordOf(plain) is { offered: true }, "nobody asked for a raider of eighteen");
            HExpect("h31", Prisoners.RecordOf(warlord) is { lw_kind: HostageKind.None, offered: false },
                "the minor disappeared or became a hostage while the other prisoner grew up");
            // captives20 loads an actual underage Warlord record written by 0.20.
        }

        /// <summary>h30: the town that asked for a hostage of lower rank shuts its gates before the answer: the letter names the next open one, which pays and takes them in.
        /// With every gate shut nothing is paid, and the true reason is given.</summary>
        private static void H30(HX x)
        {
            x.fs.treasury = 20000f;
            Pawn ruler = HFresh(x);
            HLeader(x, ruler);
            HCapture(x, ruler);
            Figure w = HWarlord(x, x.k);
            HStrip(w.pawn);
            HCapture(x, w.pawn);
            PrisonerRecord r = Prisoners.RecordOf(w.pawn);
            Faction third = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(y => y != x.f && !y.IsPlayer && !y.defeated && !y.Hidden && y.def.humanlikeFaction);
            if (r == null || Hostages.CountingFor(x.f) is not { } first || first == r || !Hostages.IsHostage(r)) { problems.Add("h30: the warlord is no hostage of lower rank"); return; }
            if (third == null) throw new HSkip("no third faction");
            var shut = new List<CompSettlementLife>();
            void Shut(Settlement s)
            {
                CompSettlementLife life = s.GetComponent<CompSettlementLife>();
                (life.sickKind, life.sickSince) = (SickKind.Plague, SimClock.Now - 3 * GenDate.TicksPerDay);
                shut.Add(life);
                if (!Sickness.Shut(life)) throw new HSkip("sickness is off");
            }
            x.k.SetFaction(third);
            try
            {
                Prisoners.TestOfferNow = true;
                Prisoners.DailyCheck(x.comp);
                Prisoners.TestOfferNow = false;
                ChoiceLetter_Ransom offer = HOffers(w.pawn).FirstOrDefault();
                Settlement asked = Prisoners.RansomTown(r, x.f);
                if (offer == null || asked == null || asked == x.k) { problems.Add($"h30: no letter ({offer == null}) or no other town ({asked?.Label})"); return; }
                string Text()
                {
                    offer.RefreshWarning();
                    return offer.Text.Resolve().StripTags();
                }
                HExpect("h30", offer.Text.Resolve().StripTags().StartsWith($"A messenger from {asked.Label} brings"), $"the letter does not come from {asked.Label}: {offer.Text.Resolve().StripTags()}");
                Shut(asked);
                Settlement next = Prisoners.RansomTown(r, x.f);
                if (next == null) throw new HSkip("no second open town");
                HExpect("h30", next != asked && Text().StartsWith($"A messenger from {next.Label} brings"), $"with {asked.Label} shut the letter does not name {next.Label}: {Text()}");
                int silver = Demands.ColonySilver(x.map);
                float treasury = x.fs.treasury, before = asked.GetComponent<CompSettlementLife>().garrison, garrison = next.GetComponent<CompSettlementLife>().garrison;
                var open = new List<Settlement>();
                while (Prisoners.RansomTown(r, x.f) is { } more && open.Count < 1000)
                {
                    open.Add(more);
                    Shut(more);
                }
                HExpect("h30", Prisoners.TryAcceptRansom(w.pawn, offer.amount, offer.captured) == OfferResult.Moot && Demands.ColonySilver(x.map) == silver && w.pawn.IsPrisonerOfColony,
                    "a ransom was paid although every gate is shut");
                HExpect("h30", Prisoners.MootReason(w.pawn, offer.captured) == "LW_Moot_Gates".Translate().Resolve(), $"not the true reason: {Prisoners.MootReason(w.pawn, offer.captured)}");
                string nobody = Text();
                HExpect("h30", !nobody.Contains(x.k.Label) && !nobody.Contains("A messenger from") && nobody.Contains("nobody can pay now"), $"with every gate shut the letter does not say that nobody can pay: {nobody}");
                string plain = Prisoners.RansomText(r, x.f, offer.amount).Resolve().StripTags();
                HExpect("h30", !plain.Contains(x.k.Label) && plain.Contains("nobody can pay now"), $"with every gate shut the letter for a common prisoner does not say so: {plain}");
                foreach (int amount in new[] { 0, offer.amount })
                {
                    string hostage = Prisoners.HostageText(r, x.f, amount, peace: true).Resolve().StripTags();
                    HExpect("h30", !hostage.Contains(x.k.Label) && hostage.Contains("nobody can pay"), $"with every gate shut the letter for a hostage ({amount} silver) names the fallen town, or does not say that nobody can pay: {hostage}");
                }
                HExpect("h30", offer.Choices.Any(o => o.disabled && HText(o).StartsWith("LW_RansomAccept".Translate(offer.amount).Resolve())), "the ransom can be taken although nobody can pay it");
                foreach (Settlement s in open) Sickness.Clear(s.GetComponent<CompSettlementLife>());
                HExpect("h30", Text().StartsWith("A messenger from "), $"with the gates open again the letter names no town: {Text()}");
                int favourite = HomewardChecks.CheckRecognition ? HomewardChecks.Favourite(w.pawn) : -1;
                HExpect("h30", Prisoners.TryAcceptRansom(w.pawn, offer.amount, offer.captured) == OfferResult.Done && Demands.ColonySilver(x.map) == silver + offer.amount && x.fs.treasury == treasury - offer.amount,
                    $"paid {Demands.ColonySilver(x.map) - silver} silver, expected {offer.amount}");
                if (HomewardChecks.CheckRecognition) HExpect("h30", TheyRememberCompat.ToldOf(w.pawn) && HomewardChecks.Recognised(w.pawn, favourite), "They Remember lost the favourite colonist");
                HomewardChecks.Walk(w.pawn);
                HExpect("h30", Mathf.Abs(next.GetComponent<CompSettlementLife>().garrison - garrison - 10f) < 0.01f && asked.GetComponent<CompSettlementLife>().garrison == before,
                    $"the hostage did not go to {next.Label}, or went to {asked.Label} behind shut gates");
            }
            finally
            {
                Prisoners.TestOfferNow = false;
                foreach (CompSettlementLife s in shut) Sickness.Clear(s);
                x.k.SetFaction(x.f);
            }
        }

        /// <summary>h11: peace for the return.</summary>
        private static void H11(HX x)
        {
            if (PlayerDiplomacy.PeaceCapped(x.f)) throw new HSkip("peace is capped for this faction");
            Figure w = HWarlord(x, x.k);
            HStrip(w.pawn);
            HCapture(x, w.pawn);
            PrisonerRecord r = Prisoners.RecordOf(w.pawn);
            if (r == null)
            {
                problems.Add("h11: no record");
                return;
            }
            HQueueRevenge(x, x.f, x.k, w.pawn.thingIDNumber, -1);
            HQueueRevenge(x, x.f, x.l, -1, -1);
            Faction g = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(y => y != x.f && !y.IsPlayer && !y.defeated && FactionState.IsSimulated(y) && x.comp.StateFor(y)?.settlements.Count > 0);
            PendingRevenge other = null;
            int gQueued = g == null ? 0 : HQueuedRevenge(g);
            if (g != null) other = HQueueRevenge(x, g, x.comp.StateFor(g).settlements[0].Settlement, -1, -1);
            float garrison = x.kl.garrison;
            int peaces = HChronicle(x.comp, "LW_HostagePeace"), captured = r.capturedTick;
            int favourite = HomewardChecks.CheckRecognition ? HomewardChecks.Favourite(w.pawn) : -1;
            w.pawn.health.RemoveAllHediffs();
            Hostages.AcceptPeace(w.pawn, captured);
            HExpect("h11", w.pawn.Spawned && w.pawn.guest.Released && Homeward.TripOf(w.pawn) is { Leaving: true, reason: HomewardReason.Peace }
                && x.kl.garrison == garrison, "the hostage did not start walking or the town counted them too soon");
            int goodwill = x.f.GoodwillWith(Faction.OfPlayer);
            HomewardChecks.Walk(w.pawn);
            HExpect("h11", x.f.GoodwillWith(Faction.OfPlayer) == goodwill && x.kl.captiveNews == CaptiveNews.Released, "another goodwill reward or wrong news for peace");
            HExpect("h11", !x.f.HostileTo(Faction.OfPlayer), "the faction is still hostile");
            HExpect("h11", !w.pawn.Spawned && !w.pawn.IsPrisonerOfColony, "the hostage did not go home");
            if (HomewardChecks.CheckRecognition) HExpect("h11", TheyRememberCompat.ToldOf(w.pawn) && HomewardChecks.Recognised(w.pawn, favourite), "They Remember lost the favourite colonist");
            HExpect("h11", Prisoners.RecordOf(w.pawn) == null, "the record is still there");
            HExpect("h11", HChronicle(x.comp, "LW_HostagePeace") == peaces + 1, "no chronicle line for the peace");
            HExpect("h11", w.role == FigureRole.Warlord && Figures.HeldLine(w) == null && w.deeds.Any(id => x.comp.chronicle.Get(id)?.def.defName == "LW_HostagePeace"),
                $"the warlord is a {w.role} after the peace, or the peace is not among their deeds");
            HExpect("h11", x.comp.revenge.All(e => e.factionId != x.f.loadID) && HQueuedRevenge(x.f) == 0, $"a vendetta of the faction survived ({x.comp.revenge.Count(e => e.factionId == x.f.loadID)} entries, {HQueuedRevenge(x.f)} queued)");
            if (other != null) HExpect("h11", x.comp.revenge.Contains(other) && HQueuedRevenge(g) == gQueued + 1, "another faction's vendetta was purged");
            HExpect("h11", Mathf.Abs(x.kl.garrison - garrison - 10f) < 0.01f, $"garrison {garrison} -> {x.kl.garrison}, expected +10");
            // A raid whose entry is gone is called off by peace too; another faction's stays.
            HQueueIncident(x, x.f);
            if (g != null) HQueueIncident(x, g);
            int gOrphans = g == null ? 0 : HQueuedRevenge(g);
            Revenge.CancelAllFor(x.comp, x.f);
            HExpect("h11", HQueuedRevenge(x.f) == 0, $"a queued raid with no entry survived peace ({HQueuedRevenge(x.f)})");
            if (g != null) HExpect("h11", HQueuedRevenge(g) == gOrphans, "another faction's queued raid was removed by peace");
        }

        /// <summary>h32: the home of a hostage fell, another town asks in its place: peace sends them to that town, as its offer said.</summary>
        private static void H32(HX x)
        {
            if (PlayerDiplomacy.PeaceCapped(x.f)) throw new HSkip("peace is capped for this faction");
            Faction third = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(y => y != x.f && !y.IsPlayer && !y.defeated && !y.Hidden && y.def.humanlikeFaction);
            if (third == null) throw new HSkip("no third faction");
            Figure w = HWarlord(x, x.k);
            HStrip(w.pawn);
            HCapture(x, w.pawn);
            PrisonerRecord r = Prisoners.RecordOf(w.pawn);
            x.k.SetFaction(third);
            try
            {
                Settlement town = r == null ? null : Prisoners.RansomTown(r, x.f);
                if (town == null || town == x.k) { problems.Add($"h32: no record ({r == null}) or no other town ({town?.Label})"); return; }
                CompSettlementLife life = town.GetComponent<CompSettlementLife>();
                float garrison = life.garrison;
                string fallen = r.homeName;
                w.pawn.health.RemoveAllHediffs();
                Hostages.AcceptPeace(w.pawn, r.capturedTick);
                HExpect("h32", Homeward.TripOf(w.pawn) is { reason: HomewardReason.Peace } trip && trip.townId == town.ID, $"the hostage does not set out for {town.Label}: town {Homeward.TripOf(w.pawn)?.townId}");
                string told = "LW_HostagePeaceDone".Translate(x.f.NameColored.Named("FACTION"), w.pawn.Named("PAWN"), town.Label.Named("HOME")).Resolve().StripTags();
                HExpect("h32", Find.Archive.ArchivablesListForReading.OfType<Message>().Any(m => m.text.StripTags() == told), $"no message that names {town.Label} (the fallen home is {fallen})");
                HomewardChecks.Walk(w.pawn);
                HExpect("h32", Mathf.Abs(life.garrison - garrison - 10f) < 0.01f, $"garrison of {town.Label} {garrison} -> {life.garrison}, expected +10");
            }
            finally
            {
                x.k.SetFaction(x.f);
            }
        }

        /// <summary>h33: what visitors tell of their stay at home: a gift to another town of their faction is none of it, and nobody tells when nobody left.</summary>
        private static void H33(HX x)
        {
            HStance(x.f, false);
            float fame = x.kl.fame;
            var visit = new IncidentContext { kind = ContextKind.Visit, factionId = x.f.loadID, originId = x.k.ID, originName = x.k.Label, goodwillAtStart = x.f.PlayerGoodwill };
            x.comp.contexts.Add(visit);
            try
            {
                int Gift(Settlement to)
                {
                    int was = x.f.PlayerGoodwill;
                    var info = new ActiveTransporterInfo();
                    Thing silver = ThingMaker.MakeThing(ThingDefOf.Silver);
                    silver.stackCount = 400;
                    if (!info.innerContainer.TryAdd(silver)) throw new HSkip("the pod did not take the silver");
                    FactionGiftUtility.GiveGift(new List<ActiveTransporterInfo> { info }, to);
                    return x.f.PlayerGoodwill - was;
                }
                int far = Gift(x.l);
                HExpect("h33", far >= 4, $"precondition: 400 silver to {x.l.Label} are worth {far} goodwill");
                HExpect("h33", x.f.PlayerGoodwill - visit.goodwillAtStart == 0, $"a gift to {x.l.Label} counts for the visitors from {x.k.Label}: {x.f.PlayerGoodwill - visit.goodwillAtStart}");
                int start = visit.goodwillAtStart, own = Gift(x.k);
                HExpect("h33", own > 0 && visit.goodwillAtStart == start, $"a gift of {own} goodwill to their own town no longer counts");
                int complaints = HChronicle(x.comp, "LW_GuestsComplained");
                (x.kl.fame, visit.pawnsExited) = (0f, 0);
                Fame.Notify_VisitEnded(visit, x.kl, -20);
                HExpect("h33", x.kl.fame < 0f && HChronicle(x.comp, "LW_GuestsComplained") == complaints, $"nobody left the map: fame {x.kl.fame}, {HChronicle(x.comp, "LW_GuestsComplained") - complaints} complaint(s) told at home");
                visit.pawnsExited = 1;
                Fame.Notify_VisitEnded(visit, x.kl, -20);
                HExpect("h33", HChronicle(x.comp, "LW_GuestsComplained") == complaints + 1, "one who came home did not complain");
            }
            finally
            {
                x.comp.contexts.Remove(visit);
                x.kl.fame = fame;
            }
        }

        /// <summary>h12 (guard): no peace offered at peace.</summary>
        private static void H12(HX x)
        {
            HStance(x.f, false);
            Figure w = HWarlord(x, x.k);
            HStrip(w.pawn);
            x.fs.treasury = 1e6f;
            HCapture(x, w.pawn);
            Prisoners.TestOfferNow = true;
            Prisoners.DailyCheck(x.comp);
            Prisoners.TestOfferNow = false;
            ChoiceLetter_Ransom letter = HOffers(w.pawn).FirstOrDefault();
            HExpect("h12", letter != null && !letter.peace, $"a letter at peace: {(letter == null ? "none" : "peace " + letter.peace)}");
            HExpect("h12", !Hostages.PeaceOpen(x.f, out string reason) && reason == "LW_HostagePeaceMoot".Translate().Resolve(), $"peace is open at peace ({reason})");
        }

        /// <summary>h13: the rescue is scheduled from lw_since.</summary>
        private static void H13(HX x)
        {
            int days = Tuning.T.hostageRescueDays;
            Figure w2 = HWarlord(x, x.k);
            HCapture(x, w2.pawn);
            PrisonerRecord r = Prisoners.RecordOf(w2.pawn);
            if (r == null)
            {
                problems.Add("h13: no record");
                return;
            }
            // The game is young: the clock is moved on (not lw_since back) past the rescue time.
            List<PendingRevenge> e = null;
            HAdvance(GenDate.TicksPerDay * (days + 1), () =>
            {
                Prisoners.DailyCheck(x.comp);
                e = HRescues(x, w2.pawn);
            });
            HExpect("h13", e.Count == 1 && e[0].homeId == x.k.ID && e[0].figureId == -1 && !e[0].queued, $"{e.Count} rescue entries after the clock ran out");
            HExpect("h13", r.lw_rescues == 0, $"lw_rescues {r.lw_rescues} before the rescue is queued");
            HAdvance(GenDate.TicksPerDay * (days + 1), () => Prisoners.DailyCheck(x.comp));
            HExpect("h13", HRescues(x, w2.pawn).Count == 1, "a second rescue was scheduled");
            HClean(x);
            Figure w3 = HWarlord(x, x.k);
            HCapture(x, w3.pawn);
            PrisonerRecord r3 = Prisoners.RecordOf(w3.pawn);
            if (r3 == null)
            {
                problems.Add("h13: no second record");
                return;
            }
            // Captured a while ago, counting only since now: the clock is lw_since's.
            HAdvance(GenDate.TicksPerDay * (days + 5), () =>
            {
                r3.lw_since = HNow;
                Prisoners.DailyCheck(x.comp);
            });
            HExpect("h13", HRescues(x, w3.pawn).Count == 0, "the rescue clock ran from the capture, not from lw_since");
        }

        /// <summary>h14: a rescue fires, or waits for the hostage.</summary>
        private static void H14(HX x)
        {
            Figure w2 = HWarlord(x, x.k);
            HCapture(x, w2.pawn);
            PrisonerRecord r = Prisoners.RecordOf(w2.pawn);
            if (r == null)
            {
                problems.Add("h14: no record");
                return;
            }
            HLastBigField.SetValue(x.map.StoryState, -999999);
            int now = HNow;
            x.comp.revenge.Add(new PendingRevenge { factionId = x.f.loadID, homeId = x.k.ID, fireTicks = now, lw_rescuePawn = w2.pawn.thingIDNumber });
            Revenge.DailyCheck(x.comp);
            PendingRevenge q = HRescues(x, w2.pawn).FirstOrDefault();
            HExpect("h14", q != null && q.queued, "the due rescue was not queued");
            QueuedIncident qi = HQueue().FirstOrDefault(i => i.FiringIncident?.parms?.questTag == Revenge.QuestTag && i.FiringIncident.parms.faction == x.f);
            // On a save with one home map this cannot tell the hostage's map from the colony's home: it holds for either reading.
            if (Find.Maps.Count(m => m.IsPlayerHome) < 2) Log.Message($"{HT}h14: one home map: the target check cannot tell the hostage's map from home");
            HExpect("h14", qi != null && qi.FiringIncident.parms.target == w2.pawn.MapHeld, "the queued raid does not target the hostage's map");
            HExpect("h14", r.lw_rescues == 1 && r.lw_rescueDue == now, $"lw_rescues {r.lw_rescues}, lw_rescueDue {r.lw_rescueDue} (now {now})");
            Faction other = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(f => f != x.f && !f.defeated
                && FactionState.IsSimulated(f) && f.HostileTo(Faction.OfPlayer));
            if (other != null && x.map == Neighbourhood.Home)
            {
                var second = new PendingRevenge { factionId = other.loadID, fireTicks = now };
                x.comp.revenge.Add(second);
                Revenge.DailyCheck(x.comp);
                HExpect("h14", !second.queued && second.fireTicks > now && HQueuedRevenge(other) == 0, "two raids queued for one home");
                HPurgeRevenge(x.comp, other);
            }
            // A hostage on the road: the rescue waits three days.
            HPurgeRevenge(x.comp, x.f);
            HCaravan(x, w2.pawn);
            x.comp.revenge.Add(new PendingRevenge { factionId = x.f.loadID, homeId = x.k.ID, fireTicks = now, lw_rescuePawn = w2.pawn.thingIDNumber });
            Revenge.DailyCheck(x.comp);
            PendingRevenge p = HRescues(x, w2.pawn).FirstOrDefault();
            HExpect("h14", p != null && !p.queued && p.fireTicks == now + GenDate.TicksPerDay * 3, $"a rescue with the hostage away: {(p == null ? "dropped" : p.queued ? "queued" : "postponed to " + (p.fireTicks - now))}");
            HExpect("h14", r.lw_rescues == 1, $"lw_rescues {r.lw_rescues} after a postponed rescue");
        }

        /// <summary>h15: a rescue is called off.</summary>
        private static void H15(HX x)
        {
            Figure w2 = HWarlord(x, x.k);
            HCapture(x, w2.pawn);
            HQueueRevenge(x, x.f, x.k, w2.pawn.thingIDNumber, -1);
            x.comp.revenge.Add(new PendingRevenge { factionId = x.f.loadID, homeId = x.k.ID, fireTicks = HNow + GenDate.TicksPerDay * 6, lw_rescuePawn = w2.pawn.thingIDNumber });
            w2.pawn.guest.SetGuestStatus(null);
            HAway(w2.pawn);
            Prisoners.DailyCheck(x.comp);
            HExpect("h15", HRescues(x, w2.pawn).Count == 0 && HQueuedRevenge(x.f) == 0, $"a released hostage's rescues stay ({HRescues(x, w2.pawn).Count} entries, {HQueuedRevenge(x.f)} queued)");
            HClean(x);
            Figure w3 = HWarlord(x, x.k);
            HCapture(x, w3.pawn);
            HQueueRevenge(x, x.f, x.k, w3.pawn.thingIDNumber, -1);
            LivingWorldMod.Stored.hostages = false;
            Prisoners.DailyCheck(x.comp);
            LivingWorldMod.Stored.hostages = true;
            HExpect("h15", HRescues(x, w3.pawn).Count == 0 && HQueuedRevenge(x.f) == 0, "with the setting off a queued rescue was not called off");
        }

        /// <summary>h16: the breakout.</summary>
        private static void H16(HX x)
        {
            Figure w3 = HWarlord(x, x.k);
            HCapture(x, w3.pawn);
            PrisonerRecord r = Prisoners.RecordOf(w3.pawn);
            if (r == null)
            {
                problems.Add("h16: no record");
                return;
            }
            int calls = 0;
            bool escapes = true;
            Hostages.Breakout = p =>
            {
                calls++;
                return escapes ? new List<Pawn> { p } : new List<Pawn>();
            };
            Hostages.TestBreakoutAlways = true;
            int breakouts = Hostages.StatBreakouts;
            r.lw_rescueDue = HNow;
            HRaidLord(x, x.f, x.map);
            HExpect("h16", calls == 0 && r.lw_rescueDue == HNow, "an unrelated raid used the rescue");
            void Rescue(Pawn pawn)
            {
                Bridge.Scope = new IncidentContext { kind = ContextKind.Raid, originId = x.k.ID, factionId = x.f.loadID, rescuePawn = pawn.thingIDNumber };
                try { HRaidLord(x, x.f, x.map); }
                finally { Bridge.Scope = null; }
            }
            Rescue(w3.pawn);
            HExpect("h16", calls == 1, $"{calls} breakouts for the first raid lord");
            HExpect("h16", r.lw_rescueDue == -1, $"the due stays ({r.lw_rescueDue})");
            HExpect("h16", Hostages.StatBreakouts == breakouts + 1, "no breakout message");
            Rescue(w3.pawn);
            HExpect("h16", calls == 1, "a second raid lord started another breakout");
            r.lw_rescueDue = HNow;
            HCaravan(x, w3.pawn);
            Rescue(w3.pawn);
            HExpect("h16", calls == 1 && r.lw_rescueDue >= 0, $"a breakout with the hostage away (calls {calls}, due {r.lw_rescueDue})");
            HClean(x);
            Figure w4 = HWarlord(x, x.k);
            HCapture(x, w4.pawn);
            PrisonerRecord r4 = Prisoners.RecordOf(w4.pawn);
            escapes = false;
            calls = 0;
            breakouts = Hostages.StatBreakouts;
            if (r4 != null) r4.lw_rescueDue = HNow;
            Rescue(w4.pawn);
            HExpect("h16", calls == 1 && Hostages.StatBreakouts == breakouts, $"nobody escaped: calls {calls}, breakouts {Hostages.StatBreakouts - breakouts}");
            // Another hostile faction's raid: no breakout. Its lord's removal at clean-up must not bill its origin town.
            Faction g = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(y => y != x.f && !y.IsPlayer && FactionState.IsSimulated(y) && y.HostileTo(Faction.OfPlayer) && x.comp.StateFor(y)?.settlements.Count > 0);
            if (g != null && r4 != null)
            {
                List<(CompSettlementLife life, float garrison, bool init)> gTowns = x.comp.StateFor(g).settlements.Select(s => (s, s.garrison, s.initialized)).ToList();
                foreach ((CompSettlementLife life, _, _) in gTowns)
                {
                    life.initialized = true;
                    life.garrison = 1000f;
                }
                escapes = true;
                calls = 0;
                r4.lw_rescueDue = HNow;
                Lord gLord = HRaidLord(x, g, x.map);
                HExpect("h16", calls == 0 && r4.lw_rescueDue >= 0, $"another faction's raid started a breakout (calls {calls})");
                IncidentContext gCtx = Bridge.ContextOf(gLord);
                HExpect("h16", gCtx != null && gTowns.Any(t => t.life.Settlement.ID == gCtx.originId), "precondition: the other faction's raid lord has no context at one of its towns");
                HClean(x);
                foreach ((CompSettlementLife life, float garrison, bool init) in gTowns)
                    HExpect("h16", life.garrison == garrison && life.initialized == init, $"clean-up changed another faction's town {life.Settlement.Label}: garrison {life.garrison} (was {garrison}), initialized {life.initialized} (was {init})");
                Figure w6 = HWarlord(x, x.k);
                HCapture(x, w6.pawn);
                r4 = Prisoners.RecordOf(w6.pawn);
            }
            else Log.Message($"{HT}h16: another hostile faction: SKIP (none)");
            if (r4 != null)
            {
                r4.lw_rescueDue = HNow;
                HAdvance(GenDate.TicksPerDay * 10, () => Prisoners.DailyCheck(x.comp));
                HExpect("h16", r4.lw_rescueDue == -1, $"a lapsed due stays ({r4.lw_rescueDue})");
            }
            // The breakout is not the arriving band's: vanilla makes its lords inside the call, while the band's incident scope is set, and
            // they get no raid context.
            HClean(x);
            Figure w5 = HWarlord(x, x.k);
            HCapture(x, w5.pawn);
            PrisonerRecord r5 = Prisoners.RecordOf(w5.pawn);
            if (r5 != null)
            {
                bool scopeInHook = true;
                Lord breakLord = null;
                Hostages.Breakout = p =>
                {
                    scopeInHook = Bridge.Scope != null;
                    breakLord = HLord(x, x.f, x.map, () => new LordJob_PrisonBreak(x.map.Center, x.map.Center, -1));
                    return new List<Pawn> { p };
                };
                escapes = true;
                r5.lw_rescueDue = HNow;
                var band = new IncidentContext { kind = ContextKind.Raid, rescuePawn = w5.pawn.thingIDNumber, originId = x.k.ID, originName = x.k.Label, factionId = x.f.loadID, createdTicks = HNow, mapLabel = x.map.Parent?.Label };
                Bridge.Scope = band;
                try
                {
                    HRaidLord(x, x.f, x.map);
                    HExpect("h16", Bridge.Scope == band, "the band's incident scope was not put back after the breakout");
                }
                finally
                {
                    Bridge.Scope = null;
                }
                HExpect("h16", breakLord != null, "the breakout hook did not run");
                HExpect("h16", !scopeInHook, "the breakout ran inside the band's incident scope");
                HExpect("h16", breakLord != null && !x.comp.contexts.Any(c => c.lordId == breakLord.loadID), "a prison-break lord got the arriving band's raid context");
            }
            else problems.Add("h16: no record for the scope part");
        }

        private static void HEscapeAsserts(HX x, string id, Pawn p, Figure fig, int escapedBefore, int releasedBefore, float grudgeBefore)
        {
            HExpect(id, Prisoners.RecordOf(p) == null, "the record is still there");
            HExpect(id, !p.IsPrisonerOfColony, "the escaped pawn is still the colony's prisoner");
            HExpect(id, fig == null || fig.status == FigureStatus.Active, $"figure {fig?.status}");
            HExpect(id, HChronicle(x.comp, "LW_HostageEscaped") == escapedBefore + 1, "no chronicle line for the escape");
            HExpect(id, HChronicle(x.comp, "LW_PrisonerReleased") == releasedBefore, "an escape was credited as a release");
            HExpect(id, Mathf.Abs(Diplomacy.GrudgeAgainst(x.fs, Faction.OfPlayer) - grudgeBefore) < 0.01f, "an escape changed their grudge");
            HExpect(id, Hostages.ShieldedHome(x.f) == -1, "the shield stays after the escape");
        }

        /// <summary>h17: escape at the gate, checked before any daily check.</summary>
        private static void H17(HX x)
        {
            Figure w = HWarlord(x, x.k);
            HCapture(x, w.pawn);
            HExpect("h17", w.pawn.IsPrisonerOfColony && w.pawn.Spawned, "precondition: a spawned prisoner");
            int escaped = HChronicle(x.comp, "LW_HostageEscaped"), released = HChronicle(x.comp, "LW_PrisonerReleased");
            float grudge = Diplomacy.GrudgeAgainst(x.fs, Faction.OfPlayer);
            HQueueRevenge(x, x.f, x.k, w.pawn.thingIDNumber, -1);
            x.comp.revenge.Add(new PendingRevenge { factionId = x.f.loadID, homeId = x.k.ID, fireTicks = HNow + GenDate.TicksPerDay * 6, lw_rescuePawn = w.pawn.thingIDNumber });
            w.pawn.ExitMap(false, Rot4.North);
            HEscapeAsserts(x, "h17", w.pawn, w, escaped, released, grudge);
            HExpect("h17", HRescues(x, w.pawn).Count == 0 && HQueuedRevenge(x.f) == 0, $"an escaped hostage's rescues stay at once ({HRescues(x, w.pawn).Count} entries, {HQueuedRevenge(x.f)} queued)");
            Pawn ruler = HFresh(x);
            HLeader(x, ruler);
            HCapture(x, ruler);
            PrisonerRecord rr = Prisoners.RecordOf(ruler);
            HExpect("h17", rr != null && rr.lw_kind == HostageKind.Ruler, "precondition: the ruler is not a Ruler hostage");
            escaped = HChronicle(x.comp, "LW_HostageEscaped");
            ruler.ExitMap(false, Rot4.North);
            HEscapeAsserts(x, "h17", ruler, null, escaped, released, grudge);
        }

        /// <summary>h18: the daily sweep, a hostage on the road, a ruler away from home.</summary>
        private static void H18(HX x)
        {
            Figure w = HWarlord(x, x.k);
            HCapture(x, w.pawn);
            w.pawn.DeSpawn();
            Find.WorldPawns.PassToWorld(w.pawn);
            HExpect("h18", w.pawn.IsPrisonerOfColony && Prisoners.EscapedNow(w.pawn), "precondition: a prisoner who left the map is not EscapedNow");
            int escaped = HChronicle(x.comp, "LW_HostageEscaped"), released = HChronicle(x.comp, "LW_PrisonerReleased");
            float grudge = Diplomacy.GrudgeAgainst(x.fs, Faction.OfPlayer);
            Prisoners.DailyCheck(x.comp);
            HEscapeAsserts(x, "h18", w.pawn, w, escaped, released, grudge);
            w.pawn.guest.SetGuestStatus(null);
            Prisoners.DailyCheck(x.comp);
            HExpect("h18", HChronicle(x.comp, "LW_PrisonerReleased") == released && Mathf.Abs(Diplomacy.GrudgeAgainst(x.fs, Faction.OfPlayer) - grudge) < 0.01f, "a redressed escapee was credited as a release");
            HClean(x);
            Pawn ruler = HFresh(x);
            HLeader(x, ruler);
            HCapture(x, ruler);
            HCaravan(x, ruler);
            HExpect("h18", !Prisoners.EscapedNow(ruler), "a ruler in a caravan has escaped");
            bool patient = true;
            Patch_Hospital_ValidPatient.Postfix(ruler, ref patient);
            HExpect("h18", !patient, "Hospital took a captive from a caravan");
            Prisoners.DailyCheck(x.comp);
            PrisonerRecord rr = Prisoners.RecordOf(ruler);
            HExpect("h18", rr != null, "the record of a hostage in a caravan was dropped");
            HExpect("h18", Hostages.CountingFor(x.f)?.pawn == ruler, "the ruler on the road does not count");
            HExpect("h18", Hostages.ShieldedHome(x.f) == -1, "a hostage on the road shields");
            for (int i = 0; i < 10; i++) SettlementOps.Notify_CapitalFell(x.k, x.f, null);
            HExpect("h18", x.f.leader == ruler && !ruler.Dead, "a ruler held by the colony was deposed or killed with a fallen capital");
        }

        /// <summary>h19: sold, kidnapped.</summary>
        private static void H19(HX x)
        {
            Pawn colonist = x.map.mapPawns.FreeColonistsSpawned.FirstOrDefault();
            Faction third = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(y => y != x.f && !y.IsPlayer && !y.defeated && !y.Hidden && y.def.humanlikeFaction);
            if (colonist == null || third == null) throw new HSkip("no colonist or no third faction");
            Figure w = HWarlord(x, x.k);
            HCapture(x, w.pawn);
            PawnKindDef traderKind = DefDatabase<PawnKindDef>.AllDefs.FirstOrDefault(d => d.trader && d.RaceProps.Humanlike);
            if (traderKind == null) throw new HSkip("no trader pawn kind");
            Pawn trader = PawnGenerator.GeneratePawn(new PawnGenerationRequest(traderKind, third, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true, canGeneratePawnRelations: false));
            trader.mindState.wantsToTradeWithColony = true;
            PawnComponentsUtility.AddAndRemoveDynamicComponents(trader, actAsIfSpawned: true);
            x.pawns.Add(trader);
            int sold = HChronicle(x.comp, "LW_HostageSold"), released = HChronicle(x.comp, "LW_PrisonerReleased");
            float grudge = Diplomacy.GrudgeAgainst(x.fs, Faction.OfPlayer);
            w.pawn.PreTraded(TradeAction.PlayerSells, colonist, trader);
            w.pawn.SetFaction(third);
            HAway(w.pawn);
            HExpect("h19", w.status == FigureStatus.Gone, $"the sold warlord's figure is {w.status}");
            HExpect("h19", Figures.FindFor(x.k.ID, FigureRole.Warlord) != w, "a sold warlord is still the town's warlord");
            HExpect("h19", HChronicle(x.comp, "LW_HostageSold") == sold + 1, "no chronicle line for the sale");
            HExpect("h19", Mathf.Abs(Diplomacy.GrudgeAgainst(x.fs, Faction.OfPlayer) - grudge - 25f) < 0.5f, $"grudge {grudge} -> {Diplomacy.GrudgeAgainst(x.fs, Faction.OfPlayer)}, expected +25");
            Prisoners.DailyCheck(x.comp);
            HExpect("h19", HChronicle(x.comp, "LW_PrisonerReleased") == released && Prisoners.RecordOf(w.pawn) == null, "a sold prisoner was credited as a release");
            // Sold without the patch's help (an older save): the daily check finds it.
            Figure b = HWarlord(x, x.l);
            HCapture(x, b.pawn);
            b.pawn.guest.SetGuestStatus(null);
            b.pawn.SetFaction(null);
            // The check runs before the world takes the pawn: handing a factionless humanlike to the world gives them a random faction
            // (vanilla's Notify_PassedToWorld), which would make this a release or a loss.
            HExpect("h19", b.pawn.Faction == null && !b.pawn.IsPrisonerOfColony && !PawnUtility.IsKidnappedPawn(b.pawn), $"precondition: the pawn to be found sold is of {b.pawn.Faction?.Name ?? "no faction"}, prisoner {b.pawn.IsPrisonerOfColony}, kidnapped {PawnUtility.IsKidnappedPawn(b.pawn)}");
            Prisoners.DailyCheck(x.comp);
            HAway(b.pawn);
            HExpect("h19", b.status == FigureStatus.Gone, $"a prisoner found sold: figure {b.status}");
            HExpect("h19", HChronicle(x.comp, "LW_HostageSold") == sold + 2, $"no chronicle line for the sale the daily check found ({HChronicle(x.comp, "LW_HostageSold") - sold} of 2)");
            HExpect("h19", Mathf.Abs(Diplomacy.GrudgeAgainst(x.fs, Faction.OfPlayer) - grudge - 50f) < 0.5f, $"grudge {grudge} -> {Diplomacy.GrudgeAgainst(x.fs, Faction.OfPlayer)}, expected +50 for the two sales");
            HExpect("h19", HChronicle(x.comp, "LW_PrisonerReleased") == released && Prisoners.RecordOf(b.pawn) == null, "a prisoner found sold was credited as a release");
            Figure c = HWarlord(x, x.l);
            HCapture(x, c.pawn);
            Pawn kidnapper = HFresh(x, third);
            third.kidnapped.Kidnap(c.pawn, kidnapper);
            Prisoners.DailyCheck(x.comp);
            HExpect("h19", c.status == FigureStatus.Gone, $"a kidnapped prisoner's figure is {c.status}");
            HExpect("h19", HChronicle(x.comp, "LW_PrisonerReleased") == released, "a kidnapped prisoner was credited as a release");
        }

        /// <summary>h20 (guard): recruited and enslaved prisoners.</summary>
        private static void H20(HX x)
        {
            Figure w = HWarlord(x, x.k);
            HCapture(x, w.pawn);
            x.comp.revenge.Add(new PendingRevenge { factionId = x.f.loadID, homeId = x.k.ID, fireTicks = HNow + GenDate.TicksPerDay * 6, lw_rescuePawn = w.pawn.thingIDNumber });
            int released = HChronicle(x.comp, "LW_PrisonerReleased");
            RecruitUtility.Recruit(w.pawn, Faction.OfPlayer);
            HExpect("h20", Prisoners.RecordOf(w.pawn) == null, "the recruit is still recorded as a prisoner until tomorrow");
            Prisoners.DailyCheck(x.comp);
            HExpect("h20", w.status == FigureStatus.Joined, $"the recruited warlord's figure is {w.status}");
            HExpect("h20", Prisoners.RecordOf(w.pawn) == null && HChronicle(x.comp, "LW_PrisonerReleased") == released, "a recruit was credited as a release or kept a record");
            HExpect("h20", HRescues(x, w.pawn).Count == 0, "a recruited hostage's rescue stays");
            if (!ModsConfig.IdeologyActive) throw new HSkip("no Ideology");
            Figure s = HWarlord(x, x.k);
            HCapture(x, s.pawn);
            s.pawn.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Slave);
            HExpect("h20", Prisoners.RecordOf(s.pawn) == null, "the enslaved pawn is still recorded as a prisoner until tomorrow");
            Prisoners.DailyCheck(x.comp);
            HExpect("h20", s.status == FigureStatus.Joined, $"the enslaved warlord's figure is {s.status}");
            HExpect("h20", Prisoners.RecordOf(s.pawn) == null && HChronicle(x.comp, "LW_PrisonerReleased") == released, "an enslaved prisoner was credited as a release or kept a record");
        }

        /// <summary>h20b: recruited, banished and arrested again before they left the map: their people's prisoner, as before they joined.</summary>
        private static void H20b(HX x)
        {
            Figure w = HWarlord(x, x.k);
            Pawn p = w.pawn;
            HCapture(x, p);
            RecruitUtility.Recruit(p, Faction.OfPlayer);
            PawnBanishUtility.Banish(p, giveThoughts: false);
            HExpect("h20b", p.Spawned && p.Faction == null && w.status == FigureStatus.Joined, $"precondition: banished at home they are of {p.Faction?.Name ?? "nobody"}, spawned {p.Spawned}, the figure is {w.status}");
            int sold = HChronicle(x.comp, "LW_HostageSold");
            p.guest.CapturedBy(Faction.OfPlayer);
            PrisonerRecord r = Prisoners.RecordOf(p);
            HExpect("h20b", p.IsPrisonerOfColony && r != null && r.factionId == x.f.loadID && r.homeId == x.k.ID, $"no record of their town: {(r == null ? "none" : $"{r.homeName} of {r.factionId}")}");
            HExpect("h20b", w.status == FigureStatus.Captured, $"the figure of the prisoner is {w.status}");
            p.guest.SetGuestStatus(null);
            HAway(p);
            Prisoners.DailyCheck(x.comp);
            HExpect("h20b", Prisoners.RecordOf(p) == null && HChronicle(x.comp, "LW_HostageSold") == sold && w.status == FigureStatus.Active, $"set free, the figure is {w.status}, sold {HChronicle(x.comp, "LW_HostageSold") - sold}");
            // A people at peace with the colony: the game sees nobody's capture and takes no goodwill, so they stay nobody's and no friends pay for them.
            Figure friend = HWarlord(x, x.k);
            HCapture(x, friend.pawn);
            RecruitUtility.Recruit(friend.pawn, Faction.OfPlayer);
            PawnBanishUtility.Banish(friend.pawn, giveThoughts: false);
            HStance(x.f, hostile: false);
            try
            {
                friend.pawn.guest.CapturedBy(Faction.OfPlayer);
                HExpect("h20b", friend.pawn.IsPrisonerOfColony && friend.pawn.Faction == null && Prisoners.RecordOf(friend.pawn) == null && friend.status == FigureStatus.Joined,
                    $"captured at peace they are of {friend.pawn.Faction?.Name ?? "nobody"}, recorded {Prisoners.RecordOf(friend.pawn) != null}, the figure is {friend.status}");
            }
            finally { HStance(x.f, hostile: true); }
            // One of the colony who is arrested stays one of the colony.
            Figure own = HWarlord(x, x.k);
            HCapture(x, own.pawn);
            RecruitUtility.Recruit(own.pawn, Faction.OfPlayer);
            own.pawn.guest.CapturedBy(Faction.OfPlayer);
            HExpect("h20b", own.pawn.Faction == Faction.OfPlayer && Prisoners.RecordOf(own.pawn) == null && own.status == FigureStatus.Joined, $"an arrested colonist is of {own.pawn.Faction?.Name ?? "nobody"}, the figure is {own.status}");
        }

        /// <summary>h21: death in captivity.</summary>
        private static void H21(HX x)
        {
            Figure w = HWarlord(x, x.k);
            HCapture(x, w.pawn);
            int died = HChronicle(x.comp, "LW_PrisonerDied");
            w.pawn.Kill(null);
            Prisoners.DailyCheck(x.comp);
            HExpect("h21", HChronicle(x.comp, "LW_PrisonerDied") == died + 1, "no chronicle line for the death");
            ChronicleEntry entry = x.comp.chronicle.entries.LastOrDefault(e => e.defName == "LW_PrisonerDied");
            PendingRevenge rev = x.comp.revenge.FirstOrDefault(e => e.factionId == x.f.loadID);
            HExpect("h21", rev != null && entry != null && rev.homeId == x.k.ID && rev.causeId == entry.id, $"revenge for the dead hostage: {(rev == null ? "none" : $"home {rev.homeId} cause {rev.causeId} (entry {entry?.id})")}");
            HExpect("h21", w.status == FigureStatus.Dead, $"the dead hostage's figure is {w.status}");
            HClean(x);
            Pawn ruler = HFresh(x);
            HLeader(x, ruler);
            Pawn parent = HFresh(x, gender: Gender.Male);
            ruler.SetFather(parent);
            HCapture(x, parent);
            HExpect("h21", Prisoners.RecordOf(parent)?.lw_kind == HostageKind.RulerKin, "precondition: the ruler's father is not RulerKin");
            parent.guest.SetGuestStatus(null);
            HAway(parent);
            parent.Kill(null);
            Prisoners.DailyCheck(x.comp);
            HExpect("h21", x.comp.revenge.All(e => e.factionId != x.f.loadID), "a hostage released and then killed brought a revenge");
            HClean(x);
            Pawn ruler2 = HFresh(x);
            HLeader(x, ruler2);
            HCapture(x, ruler2);
            Figure lesser = HWarlord(x, x.k);
            HCapture(x, lesser.pawn);
            lesser.pawn.Kill(null);
            Prisoners.DailyCheck(x.comp);
            HExpect("h21", x.comp.revenge.All(e => e.factionId != x.f.loadID), "the death of a hostage who did not count brought a revenge");
            HClean(x);
            // A dead captive whose pawn the world discarded before the daily check (the corpse gone) still died in captivity.
            Figure gone = HWarlord(x, x.k);
            HCapture(x, gone.pawn);
            int diedBefore = HChronicle(x.comp, "LW_PrisonerDied");
            gone.pawn.Kill(null);
            Corpse corpse = gone.pawn.Corpse;
            if (corpse != null && !corpse.Destroyed) corpse.Destroy();
            if (Find.WorldPawns.Contains(gone.pawn)) Find.WorldPawns.RemoveAndDiscardPawnViaGC(gone.pawn);
            else if (!gone.pawn.Discarded) gone.pawn.Discard(silentlyRemoveReferences: true);
            if (!gone.pawn.Dead || !gone.pawn.Discarded) throw new HSkip("the dead pawn could not be discarded");
            Prisoners.DailyCheck(x.comp);
            HExpect("h21", HChronicle(x.comp, "LW_PrisonerDied") == diedBefore + 1, "a dead captive whose pawn was discarded: no chronicle line for the death");
            HExpect("h21", gone.status == FigureStatus.Dead, $"a dead captive whose pawn was discarded: the figure is {gone.status}");
            HExpect("h21", x.comp.revenge.Any(e => e.factionId == x.f.loadID), "a dead captive whose pawn was discarded brought no revenge");
        }

        /// <summary>h22: captured figures are kept, matters, the setting.</summary>
        private static void H22(HX x)
        {
            Figure w = HWarlord(x, x.k);
            HCapture(x, w.pawn);
            Figures.ResetCache();
            HExpect("h22", w.status == FigureStatus.Captured, $"precondition: the figure is {w.status}");
            HExpect("h22", Figures.ShouldKeep(w.pawn), "a captive's figure is not kept");
            var isValid = AccessTools.Method(typeof(PawnGenerator), "IsValidCandidateToRedress");
            bool reusable = (bool)isValid.Invoke(null, new object[] { w.pawn, new PawnGenerationRequest(w.pawn.kindDef, x.f) });
            HExpect("h22", !reusable, "vanilla may reuse a captive's pawn");
            // The list full of figures (and no others): the captive's stays through both prunes.
            List<Figure> savedFigures = x.comp.figures.ToList();
            x.comp.figures.Clear();
            x.comp.figures.Add(w);
            var fillers = new List<Figure>();
            while (x.comp.figures.Count < Figures.MaxFigures)
            {
                var filler = new Figure { id = x.comp.NextId(), role = FigureRole.Traveller, status = FigureStatus.Active, name = "filler", deeds = new List<int> { 1, 2, 3 } };
                fillers.Add(filler);
                x.comp.figures.Add(filler);
            }
            try
            {
                w.deeds.Clear();
                Figures.Register(HFresh(x), FigureRole.Traveller, x.k);
                HExpect("h22", x.comp.figures.Contains(w), "the first prune removed a captive's figure");
                while (x.comp.figures.Count < Figures.MaxFigures)
                {
                    var filler = new Figure { id = x.comp.NextId(), role = FigureRole.Traveller, status = FigureStatus.Active, name = "filler", deeds = new List<int> { 1, 2, 3 } };
                    fillers.Add(filler);
                    x.comp.figures.Add(filler);
                }
                w.deeds.AddRange(new[] { 1, 2 });
                Figures.Register(HFresh(x), FigureRole.Traveller, x.k);
                HExpect("h22", x.comp.figures.Contains(w), "the second prune removed a captive's figure");
            }
            finally
            {
                x.comp.figures.Clear();
                x.comp.figures.AddRange(savedFigures);
                Figures.ResetCache();
            }
            List<Matter> rows = OpenMatters.Build(HNow).Where(m => m.kind == MatterKind.Hostage).ToList();
            bool works = Hostages.ShieldWorks(x.f);
            string name = Prisoners.RecordOf(w.pawn)?.name ?? "?";
            string expected = (works ? "LW_Matter_Hostage" : "LW_Matter_HostageHeld").Translate(name.Named("NAME"), x.k.Label.Named("HOME")).Resolve();
            HExpect("h22", rows.Count == 1 && rows[0].what == expected, $"matters: {rows.Count} rows, first '{rows.FirstOrDefault()?.what}', expected '{expected}'");
            // A rescue that is due today still needs its days on the way: the row must not say "any day".
            if (Prisoners.RecordOf(w.pawn) is { } captive && Hostages.NextRescueTick(captive) >= 0 && !Hostages.RescuePending(captive))
            {
                int since = captive.lw_since;
                captive.lw_since -= Hostages.NextRescueTick(captive) - HNow;
                if (captive.lw_since >= 0)
                {
                    rows = OpenMatters.Build(HNow).Where(m => m.kind == MatterKind.Hostage).ToList();
                    HExpect("h22", rows.Count == 1 && !rows[0].urgent && rows[0].dueTick == HNow + Revenge.MinDelayDays * GenDate.TicksPerDay, $"a rescue due today is told for {rows.FirstOrDefault()?.dueTick} (now {HNow})");
                }
                captive.lw_since = since;
            }
            foreach (CompSettlementLife s in x.fs.settlements)
                if (s != x.kl) s.initialized = false;
            rows = OpenMatters.Build(HNow).Where(m => m.kind == MatterKind.Hostage).ToList();
            string held = "LW_Matter_HostageHeld".Translate(name.Named("NAME"), x.k.Label.Named("HOME")).Resolve();
            HExpect("h22", !Hostages.ShieldWorks(x.f) && rows.Count == 1 && rows[0].what == held, $"matters with no other town: {rows.Count} rows, first '{rows.FirstOrDefault()?.what}'");
            foreach ((CompSettlementLife life, float garrison, bool init) in x.towns) life.initialized = init;
            x.kl.garrison = 1e6f;
            LivingWorldMod.Stored.hostages = false;
            HExpect("h22", Hostages.ShieldedHome(x.f) == -1, "with the setting off the town is shielded");
            List<int> draws = HDraws(x, 20);
            HExpect("h22", draws.Count(d => d == x.k.ID) >= 15, $"with the setting off K was the source {draws.Count(d => d == x.k.ID)} of 20 times");
            HExpect("h22", !OpenMatters.Build(HNow).Any(m => m.kind == MatterKind.Hostage), "with the setting off a hostage row is listed");
            LivingWorldMod.Stored.hostages = true;
            var off = (LivingWorldSettings)AccessTools.Field(typeof(LivingWorldMod), "Off").GetValue(null);
            HExpect("h22", off != null && !off.hostages, "the all-off settings keep the hostages setting on");
            w.pawn.guest.SetGuestStatus(null);
            HAway(w.pawn);
            Prisoners.DailyCheck(x.comp);
            HExpect("h22", !OpenMatters.Build(HNow).Any(m => m.kind == MatterKind.Hostage), "a released hostage is still listed");
        }

        /// <summary>h23: a record from an older save.</summary>
        private static void H23(HX x)
        {
            Figure w = HWarlord(x, x.k);
            HStrip(w.pawn);
            x.fs.treasury = 1e6f;
            HCapture(x, w.pawn);
            PrisonerRecord r = Prisoners.RecordOf(w.pawn);
            if (r == null)
            {
                problems.Add("h23: no record");
                return;
            }
            int now = HNow;
            r.lw_kind = HostageKind.Unknown;
            r.lw_since = -1;
            r.lw_nextOffer = -1;
            r.lw_offers = 0;
            r.offered = true;
            r.capturedTick = now - GenDate.TicksPerDay * 40;
            Prisoners.DailyCheck(x.comp);
            HExpect("h23", r.lw_kind == HostageKind.Warlord, $"lw_kind {r.lw_kind}");
            HExpect("h23", r.lw_since == now, $"lw_since {r.lw_since} (now {now})");
            HExpect("h23", r.lw_nextOffer == now + GenDate.TicksPerDay * Tuning.T.hostageOfferDays, $"lw_nextOffer {r.lw_nextOffer}");
            HExpect("h23", HOffers(w.pawn).Count == 0, "an old record's hostage was offered for at once");
            HExpect("h23", HRescues(x, w.pawn).Count == 0, "an old record's hostage had a rescue scheduled at once");
        }

        /// <summary>h24: the entry guard.</summary>
        private static void H24(HX x)
        {
            Figure a = HWarlord(x, x.k);
            HCapture(x, a.pawn);
            x.comp.preparedForRemoval = true;
            try
            {
                a.pawn.ExitMap(false, Rot4.North);
            }
            finally
            {
                x.comp.preparedForRemoval = false;
            }
            HExpect("h24", Prisoners.RecordOf(a.pawn) != null && a.pawn.IsPrisonerOfColony, "a world prepared for removal had an escape handled");
            Figure b = HWarlord(x, x.k);
            HCapture(x, b.pawn);
            using (SimClock.History(-100))
                b.pawn.ExitMap(false, Rot4.North);
            HExpect("h24", Prisoners.RecordOf(b.pawn) != null && b.pawn.IsPrisonerOfColony, "an escape in history was handled");
            Figure c = HWarlord(x, x.k);
            HCapture(x, c.pawn);
            LivingWorldMod.Stored.hostages = false;
            try
            {
                c.pawn.ExitMap(false, Rot4.North);
            }
            finally
            {
                LivingWorldMod.Stored.hostages = true;
            }
            HExpect("h24", Prisoners.RecordOf(c.pawn) == null && !c.pawn.IsPrisonerOfColony, "with the setting off an escape was not handled");
        }

        /// <summary>h26: given back to their own people, by caravan and by drop pod: a release, no sale and no escape.</summary>
        private static void H26(HX x)
        {
            Pawn colonist = x.map.mapPawns.FreeColonistsSpawned.FirstOrDefault();
            if (colonist == null) throw new HSkip("no colonist");
            foreach (bool pod in new[] { false, true })
            {
                string how = pod ? "drop pod" : "caravan";
                Figure w = HWarlord(x, x.k);
                HCapture(x, w.pawn);
                HExpect("h26", Prisoners.RecordOf(w.pawn) != null && w.status == FigureStatus.Captured, $"{how}: precondition: no captive warlord ({w.status})");
                int sold = HChronicle(x.comp, "LW_HostageSold"), escaped = HChronicle(x.comp, "LW_HostageEscaped"), released = HChronicle(x.comp, "LW_PrisonerReleased");
                float grudge = Diplomacy.GrudgeAgainst(x.fs, Faction.OfPlayer);
                w.pawn.DeSpawn();
                if (pod)
                {
                    var info = new ActiveTransporterInfo();
                    if (!info.innerContainer.TryAdd(w.pawn)) throw new HSkip("the pod did not take the prisoner");
                    var pods = new List<ActiveTransporterInfo> { info };
                    Patch_FactionGiftUtility_GiveGift_Prisoners.Prefix(pods, x.l, out var gift);
                    HExpect("h26", gift?.Count == 1, "the gift did not identify the prisoner");
                    Patch_FactionGiftUtility_GiveGift_Prisoners.Postfix(gift, __runOriginal: false);
                    Patch_FactionGiftUtility_GiveGift_Prisoners.Postfix(gift, __runOriginal: true);
                    HExpect("h26", w.pawn.IsPrisonerOfColony && Prisoners.RecordOf(w.pawn) != null
                        && HChronicle(x.comp, "LW_PrisonerReleased") == released, "released while still in the pod");
                    FactionGiftUtility.GiveGift(pods, x.l);
                }
                else
                {
                    // What the town's trader does with a gift of the caravan (Settlement_TraderTracker.GiveSoldThingToTrader).
                    Find.WorldPawns.PassToWorld(w.pawn);
                    Patch_Pawn_PreTraded_Prisoners.Prefix(w.pawn, TradeAction.PlayerSells, x.l, out var trade);
                    Patch_Pawn_PreTraded_Prisoners.Postfix(trade, __runOriginal: false);
                    HExpect("h26", trade != null && w.pawn.IsPrisonerOfColony && Prisoners.RecordOf(w.pawn) == trade
                        && HChronicle(x.comp, "LW_PrisonerReleased") == released, "released after a cancelled trade");
                    w.pawn.PreTraded(TradeAction.PlayerSells, colonist, x.l);
                }
                Prisoners.DailyCheck(x.comp);
                HExpect("h26", Prisoners.RecordOf(w.pawn) == null && !w.pawn.IsPrisonerOfColony, $"{how}: still the colony's prisoner");
                HExpect("h26", w.pawn.Faction == x.f && Find.WorldPawns.Contains(w.pawn), $"{how}: not back with their people (faction {w.pawn.Faction?.Name ?? "none"}, in the world {Find.WorldPawns.Contains(w.pawn)})");
                HExpect("h26", w.status == FigureStatus.Active, $"{how}: the warlord's figure is {w.status}");
                HExpect("h26", HChronicle(x.comp, "LW_HostageSold") == sold && HChronicle(x.comp, "LW_HostageEscaped") == escaped, $"{how}: told as a sale or an escape");
                HExpect("h26", HChronicle(x.comp, "LW_PrisonerReleased") == released + 1, $"{how}: {HChronicle(x.comp, "LW_PrisonerReleased") - released} releases told, expected 1");
                HExpect("h26", Diplomacy.GrudgeAgainst(x.fs, Faction.OfPlayer) <= grudge + 0.01f, $"{how}: grudge {grudge} -> {Diplomacy.GrudgeAgainst(x.fs, Faction.OfPlayer)}");
            }
        }

        /// <summary>h27: a recruited captive comes from the town their record names, also when another of their people's is nearer.</summary>
        private static void H27(HX x)
        {
            Figure w = HWarlord(x, x.l);
            HCapture(x, w.pawn);
            PrisonerRecord r = Prisoners.RecordOf(w.pawn);
            HExpect("h27", r != null && r.homeId == x.l.ID, $"precondition: the record names town {r?.homeId}, not {x.l.ID}");
            Settlement near = Bridge.NearestSettlement(x.f, x.map.Tile);
            if (near == x.l) throw new HSkip("the second town is the nearest one");
            try
            {
                RecruitUtility.Recruit(w.pawn, Faction.OfPlayer);
                int released = HChronicle(x.comp, "LW_PrisonerReleased");
                PawnRoot root = Roots.Of(w.pawn);
                HExpect("h27", root != null && root.settlementId == x.l.ID, $"the recruit comes from {root?.settlementName ?? "nowhere"}, expected {x.l.Label} (the nearest is {near?.Label})");
                PawnBanishUtility.Banish(w.pawn, giveThoughts: false);
                w.pawn.ExitMap(allowedToJoinOrCreateCaravan: false, Rot4.North);
                HomewardChecks.Walk(w.pawn); // the banished walk home: the town hears when they arrive
                Prisoners.DailyCheck(x.comp);
                HExpect("h27", w.pawn.Faction == x.f && HChronicle(x.comp, "LW_PrisonerReleased") == released
                    && x.l.GetComponent<CompSettlementLife>().captiveNews == CaptiveNews.CastOut, "banishment was credited as release");
            }
            finally
            {
                x.comp.roots.RemoveAll(o => o.pawn == w.pawn);
            }
        }

        /// <summary>h28: a freed captive who left the map remembers the colonist they liked, although their people are enemies.</summary>
        private static void H28(HX x)
        {
            if (!LivingWorldMod.Settings.figures) throw new HSkip("notable people are off");
            Pawn liked = x.map.mapPawns.FreeColonistsSpawned.FirstOrDefault();
            if (liked == null) throw new HSkip("no colonist");
            Pawn p = HFresh(x);
            HCapture(x, p);
            var memory = (Thought_MemorySocial)ThoughtMaker.MakeThought(ThoughtDefOf.RescuedMe);
            memory.opinionOffset = 100f;
            p.needs.mood.thoughts.memories.TryGainMemory(memory, liked);
            if (p.needs.mood.thoughts.TotalOpinionOffset(liked) < 10) throw new HSkip("the prisoner cannot like the colonist");
            p.guest.SetGuestStatus(null);
            HAway(p);
            HExpect("h28", p.MapHeld == null && x.f.HostileTo(Faction.OfPlayer), "precondition: the freed prisoner is still on a map, or no enemy");
            Prisoners.DailyCheck(x.comp);
            Figure freed = Figures.Of(p);
            HExpect("h28", freed != null && freed.role == FigureRole.Freed, $"the freed prisoner is remembered as {freed?.role.ToString() ?? "nobody"}");
            HExpect("h28", freed != null && freed.friends.Contains(liked.thingIDNumber), $"{liked.LabelShort} is not among the {freed?.friends.Count ?? 0} friends of the freed prisoner");
        }

        // ---- h25: across the save ----

        private static int hPawnId = -1, hRescuePawn = 4242, hLetterCaptured = 999;
        private static int hFactionId = -1, hHomeId = -1;

        private static void CaptiveDeathBeforeSave(LivingWorldComponent comp)
        {
            Faction enemy = Find.FactionManager.AllFactionsListForReading.First(f => FactionState.IsSimulated(f)
                && f.HostileTo(Faction.OfPlayer) && comp.StateFor(f)?.settlements.Count > 0);
            Settlement town = comp.StateFor(enemy).settlements[0].Settlement;
            Pawn dead = TestPeople.New(enemy.def.basicMemberKind ?? enemy.RandomPawnKind(), enemy);
            Find.WorldPawns.PassToWorld(dead);
            dead.Kill(null);
            dead.Corpse?.Destroy();
            comp.prisoners.Add(new PrisonerRecord
            {
                pawn = dead, diedCaptive = true, factionId = enemy.loadID, homeId = town.ID, homeName = town.Label,
                name = "h21 awaiting the daily check", lw_kind = HostageKind.Warlord
            });
            HExpect("h21", Figures.ShouldKeep(dead), "no GC protection for a pending captive death");
            Find.WorldPawns.gc.RunGC();
            HExpect("h21", !dead.Discarded && Find.WorldPawns.Contains(dead), "the captive was discarded before saving");
        }

        private static void CaptiveDeathAfterReload(LivingWorldComponent comp)
        {
            var record = comp.prisoners.Find(r => r.name == "h21 awaiting the daily check");
            HExpect("h21", record?.pawn is { Dead: true } && record.diedCaptive, "lost the death on reload");
            if (record?.pawn == null) return;
            Faction enemy = comp.FactionById(record.factionId);
            FactionState state = comp.StateFor(enemy);
            float grudge = Diplomacy.GrudgeAgainst(state, Faction.OfPlayer);
            int deaths = HChronicle(comp, "LW_PrisonerDied");
            // K1 has a separate death waiting for inspection and a vendetta in the same save.
            comp.prisoners.Remove(record);
            var saved = (comp.prisoners, comp.revenge);
            try
            {
                comp.prisoners = new() { record };
                comp.revenge = new();
                Prisoners.DailyCheck(comp);
                var entry = comp.chronicle.entries.LastOrDefault(e => e.defName == "LW_PrisonerDied");
                HExpect("h21", !comp.prisoners.Contains(record) && !Figures.ShouldKeep(record.pawn)
                    && HChronicle(comp, "LW_PrisonerDied") == deaths + 1
                    && Mathf.Abs(Diplomacy.GrudgeAgainst(state, Faction.OfPlayer) - grudge - 25f) < 0.01f,
                    "the pending death did not settle once");
                HExpect("h21", entry != null && comp.revenge.Any(r => r.homeId == record.homeId && r.causeId == entry.id),
                    "no revenge for the reloaded hostage");
            }
            finally { (comp.prisoners, comp.revenge) = saved; }
        }

        private static void HostageBeforeSave()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Faction f = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(y => FactionState.IsSimulated(y) && !y.def.permanentEnemy && comp.StateFor(y)?.settlements.Count > 0);
            if (f == null)
            {
                problems.Add("h25: no faction to save a record for");
                return;
            }
            CaptiveDeathBeforeSave(comp);
            Settlement home = comp.StateFor(f).settlements[0].Settlement;
            Pawn p = PawnGenerator.GeneratePawn(new PawnGenerationRequest(f.RandomPawnKind(), f, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true, canGeneratePawnRelations: false));
            Find.WorldPawns.PassToWorld(p);
            Find.WorldPawns.ForcefullyKeptPawns.Add(p);
            hPawnId = p.thingIDNumber;
            hFactionId = f.loadID;
            hHomeId = home.ID;
            comp.prisoners.Add(new PrisonerRecord
            {
                pawn = p, factionId = f.loadID, homeId = home.ID, homeName = home.Label, name = "hostage-h25", capturedTick = 12345, offered = true,
                lw_kind = HostageKind.Ruler, lw_nextOffer = 7001, lw_offers = 3, lw_rescues = 1, lw_since = 6002, lw_rescueDue = 5003,
            });
            comp.revenge.Add(new PendingRevenge { factionId = f.loadID, homeId = home.ID, fireTicks = 98765, lw_rescuePawn = hRescuePawn });
            var letter = (ChoiceLetter_Ransom)LetterMaker.MakeLetter(LWLetterDefOf.LW_RansomOffer);
            letter.Label = "h25";
            letter.Text = "h25";
            letter.prisoner = p;
            letter.amount = 77;
            letter.peace = true;
            letter.captured = hLetterCaptured;
            Find.LetterStack.ReceiveLetter(letter);
            comp.figures.Add(new Figure { id = comp.NextId(), role = FigureRole.Warlord, status = FigureStatus.Gone, factionId = f.loadID, homeId = home.ID, homeName = home.Label, name = "gone-h25" });
        }

        private static void HostageAfterReload()
        {
            if (hPawnId < 0) return;
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            PrisonerRecord r = comp.prisoners.FirstOrDefault(x => x.pawn != null && x.pawn.thingIDNumber == hPawnId);
            if (r == null) problems.Add("h25: the record did not survive the save");
            else
            {
                HExpect("h25", r.lw_kind == HostageKind.Ruler, $"lw_kind {r.lw_kind}");
                HExpect("h25", r.lw_nextOffer == 7001, $"lw_nextOffer {r.lw_nextOffer}");
                HExpect("h25", r.lw_offers == 3, $"lw_offers {r.lw_offers}");
                HExpect("h25", r.lw_rescues == 1, $"lw_rescues {r.lw_rescues}");
                HExpect("h25", r.lw_since == 6002, $"lw_since {r.lw_since}");
                HExpect("h25", r.lw_rescueDue == 5003, $"lw_rescueDue {r.lw_rescueDue}");
                HExpect("h25", r.capturedTick == 12345 && r.offered && r.factionId == hFactionId && r.homeId == hHomeId, "an older field of the record changed");
                comp.prisoners.Remove(r);
            }
            PendingRevenge e = comp.revenge.FirstOrDefault(x => x.lw_rescuePawn == hRescuePawn);
            HExpect("h25", e != null && e.fireTicks == 98765 && e.factionId == hFactionId, $"the rescue entry: {(e == null ? "missing" : "fire " + e.fireTicks)}");
            if (e != null) comp.revenge.Remove(e);
            ChoiceLetter_Ransom letter = Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_Ransom>().FirstOrDefault(l => l.captured == hLetterCaptured);
            HExpect("h25", letter != null && letter.peace && letter.amount == 77, $"the letter: {(letter == null ? "missing" : $"peace {letter.peace}, amount {letter.amount}")}");
            if (letter != null) Find.LetterStack.RemoveLetter(letter);
            Figure gone = comp.figures.FirstOrDefault(x => x.name == "gone-h25");
            HExpect("h25", gone != null && gone.status == FigureStatus.Gone, $"the Gone figure: {(gone == null ? "missing" : gone.status.ToString())}");
            if (gone != null) comp.figures.Remove(gone);
            Pawn p = r?.pawn ?? Find.WorldPawns.AllPawnsAliveOrDead.FirstOrDefault(x => x.thingIDNumber == hPawnId);
            if (p != null)
            {
                Find.WorldPawns.ForcefullyKeptPawns.Remove(p);
                if (!p.Discarded) Find.WorldPawns.RemoveAndDiscardPawnViaGC(p);
            }
            hCases++;
            CaptiveDeathAfterReload(comp);
            hPawnId = -1;
            Log.Message($"{HT}cases={hCases}/34");
            if (hRan && hCases != 34) problems.Add($"hostages cases={hCases}/34");
        }
    }
}
