using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>Colonists abroad (specs/abroad.md): faction F (simulated, teachable, two reachable towns) at goodwill 60
    /// and faction E for war bands; every case removes what it made and puts back what it changed.</summary>
    public static partial class PrisonerChecks
    {
        private const string AT = "[LivingWorld:test] abroad ";
        private static int aCases;
        private static bool aRan;

        private sealed class ASkip : System.Exception
        {
            public ASkip(string why) : base(why) { }
        }

        private sealed class AX
        {
            public LivingWorldComponent comp;
            public Map map;
            public Faction f, e;
            public FactionState fs, es;
            public Settlement t, u, eTown;
            public CompSettlementLife tl, ul;
            public readonly List<Pawn> pawns = new List<Pawn>();
            public readonly List<WorldParty> bands = new List<WorldParty>();
            public readonly List<Caravan> caravans = new List<Caravan>();
            public readonly List<Quest> quests = new List<Quest>();
            public HashSet<WorldParty> partiesBefore;
            public HashSet<Letter> letters;
            public HashSet<IArchivable> archive;
            public ChronicleLog.State chronicle;
            public int deeds, rootsCount;
            // The world as it was: objects whose value fields a case may change, and the arrays and lists beside them.
            public readonly List<(object target, Dictionary<System.Reflection.FieldInfo, object> fields)> objects = new List<(object, Dictionary<System.Reflection.FieldInfo, object>)>();
            public readonly List<(CompSettlementLife life, float[] stock)> stocks = new List<(CompSettlementLife, float[])>();
            public List<(Grievance g, float amount)> grievances, eGrievances;
            public Faction tOwner;
            public bool setting, prepared, sieges, noFall;
            public int? fall;
            public SimClock.State clock;
        public int outcome;
            public TechLevel? colonyTech;
            public bool alwaysInTime, noSpare, unreachable;
            public (int baseGoodwill, FactionRelationKind kind)[] relations;
            // What a killed test colonist does to the world's real ones: the memories they hold and the count of colonists killed; and what
            // the cases count or queue.
            public readonly Dictionary<Pawn, HashSet<Thought_Memory>> memories = new Dictionary<Pawn, HashSet<Thought_Memory>>();
            public int colonistsKilled;
            public List<int> splits;
            public int[] stats;
        }

        private static void AExpect(string id, bool ok, string msg)
        {
            if (!ok) problems.Add($"{id}: {msg}");
        }

        private static int ANow => Find.TickManager.TicksGame;

        private static int[] AStats() => new[] { Abroad.StatTrips, Abroad.StatTaught, Abroad.StatLearned, Abroad.StatThreatsRooted, Abroad.StatCalls, Abroad.StatCallsTooFarMarch, Abroad.StatCallsTooFarCamp, Abroad.StatGuardBattles };

        private static void AStatsSet(int[] v)
        {
            Abroad.StatTrips = v[0];
            Abroad.StatTaught = v[1];
            Abroad.StatLearned = v[2];
            Abroad.StatThreatsRooted = v[3];
            Abroad.StatCalls = v[4];
            Abroad.StatCallsTooFarMarch = v[5];
            Abroad.StatCallsTooFarCamp = v[6];
            Abroad.StatGuardBattles = v[7];
        }

        private static readonly System.Reflection.MethodInfo ARandState = AccessTools.PropertyGetter(typeof(Rand), "StateCompressed");

        private static ulong ARand() => (ulong)ARandState.Invoke(null, null);

        private static IEnumerable<FactionRelation> ARelations(AX x) =>
            new[] { x.f.RelationWith(Faction.OfPlayer), Faction.OfPlayer.RelationWith(x.f), x.f.RelationWith(x.e), x.e.RelationWith(x.f) };

        // ---- The fixture ----

        private static AX AFixture(LivingWorldComponent comp, Map map)
        {
            foreach (Faction fac in Find.FactionManager.AllFactionsListForReading)
            {
                FactionState fs = comp.StateFor(fac);
                if (fs == null || !FactionState.IsSimulated(fac) || fac.def.permanentEnemy || fac.IsPlayer || !fac.HasGoodwill || !KnowHow.Teachable(fs)) continue;
                List<CompSettlementLife> reach = fs.settlements
                    .Where(s => s.Active && s.Settlement.Faction == fac && s.Settlement.Tile.Layer == map.Tile.Layer && Find.WorldReachability.CanReach(map.Tile, s.Settlement.Tile))
                    .OrderBy(s => Find.WorldGrid.ApproxDistanceInTiles(s.Settlement.Tile, map.Tile)).ToList();
                if (reach.Count < 2) continue;
                Faction enemy = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(o => o != fac && FactionState.IsSimulated(o) && comp.StateFor(o) != null && comp.StateFor(o).settlements.Count > 0);
                if (enemy == null) continue;
                var x = new AX { comp = comp, map = map, f = fac, fs = fs, e = enemy, es = comp.StateFor(enemy), tl = reach[0], ul = reach[1], t = reach[0].Settlement, u = reach[1].Settlement };
                x.eTown = x.es.settlements.FirstOrDefault(s => s.Active)?.Settlement;
                x.partiesBefore = new HashSet<WorldParty>(WorldParty.All);
                x.letters = new HashSet<Letter>(Find.LetterStack.LettersListForReading);
                x.archive = new HashSet<IArchivable>(Find.Archive.ArchivablesListForReading);
                x.chronicle = comp.chronicle.Snapshot();
                x.deeds = comp.deeds.Count;
                x.rootsCount = comp.roots.Count;
                x.tOwner = x.t.Faction;
                x.setting = LivingWorldMod.Stored.abroad;
                x.sieges = LivingWorldMod.Stored.sieges;
                x.prepared = comp.preparedForRemoval;
                x.clock = SimClock.Save();
                x.noFall = Battle.TestNoFall;
                x.fall = Battle.TestFall;
                x.outcome = Mercenaries.TestOutcome;
                x.colonyTech = Abroad.TestColonyTech;
                x.alwaysInTime = Abroad.TestAlwaysInTime;
                x.noSpare = Abroad.TestNoSpare;
                x.unreachable = CaravanEta.TestUnreachable;
                x.relations = ARelations(x).Select(r => (r.baseGoodwill, r.kind)).ToArray();
                foreach (object o in new object[] { x.fs, x.es, x.tl, x.ul }) x.objects.Add((o, HValueFields(o)));
                foreach (CompSettlementLife life in new[] { x.tl, x.ul }) x.stocks.Add((life, (float[])life.stock.Clone()));
                x.grievances = x.fs.grievances.Select(g => (g, g.amount)).ToList();
                x.eGrievances = x.es.grievances.Select(g => (g, g.amount)).ToList();
                foreach (Map m in Find.Maps)
                    foreach (Pawn c in m.mapPawns.AllPawnsSpawned)
                        if (c.needs?.mood != null) x.memories[c] = new HashSet<Thought_Memory>(c.needs.mood.thoughts.memories.Memories);
                x.colonistsKilled = Find.StoryWatcher.statsRecord.colonistsKilled;
                x.splits = new List<int>(x.comp.pendingSplits);
                x.stats = AStats();
                AGoodwill(x, 60, false);
                return x;
            }
            return null;
        }

        /// <summary>F's stance towards the colony set directly (the maps' attack target caches are told, as <see cref="HStance"/> does); E
        /// and F are at war.</summary>
        private static void AGoodwill(AX x, int goodwill, bool hostile)
        {
            bool was = x.f.HostileTo(Faction.OfPlayer);
            foreach (FactionRelation rel in new[] { x.f.RelationWith(Faction.OfPlayer), Faction.OfPlayer.RelationWith(x.f) })
            {
                rel.baseGoodwill = goodwill;
                rel.kind = hostile ? FactionRelationKind.Hostile : FactionRelationKind.Neutral;
            }
            foreach (FactionRelation rel in new[] { x.f.RelationWith(x.e), x.e.RelationWith(x.f) }) rel.kind = FactionRelationKind.Hostile;
            if (was == hostile) return;
            foreach (Map m in Find.Maps) m.attackTargetsCache.Notify_FactionHostilityChanged(Faction.OfPlayer, x.f);
        }

        /// <summary>Everything a case made is gone: letters (answered first), parties (their pawns walk back in, or are dropped), bands,
        /// caravans, pawns and their roots and deeds.</summary>
        private static void AClean(AX x)
        {
            foreach (Letter l in Find.LetterStack.LettersListForReading.Where(l => !x.letters.Contains(l)).ToList())
            {
                if (l is ChoiceLetter_CallHome c) c.answered = true;
                Find.LetterStack.RemoveLetter(l);
            }
            foreach (IArchivable a in Find.Archive.ArchivablesListForReading.Where(a => !x.archive.Contains(a)).ToList()) Find.Archive.Remove(a);
            foreach (WorldParty p in WorldParty.All.Where(w => !x.partiesBefore.Contains(w) && !w.Destroyed).ToList())
            {
                // At the colony's tile the pawns walk into the map (never a caravan left behind).
                if (p.Faction == Faction.OfPlayer && x.map.Tile.Valid) p.Tile = x.map.Tile;
                p.Disband();
            }
            x.bands.Clear();
            foreach (Caravan c in x.caravans) RoadChecks.DisposeCaravan(c);
            x.caravans.Clear();
            foreach (Quest q in x.quests) Find.QuestManager.Remove(q);
            x.quests.Clear();
            x.comp.roots.RemoveAll(r => x.pawns.Contains(r.pawn));
            x.comp.deeds.RemoveAll(d => x.pawns.Contains(d.pawn));
            foreach (Pawn p in x.pawns) HDropPawn(p);
            x.pawns.Clear();
            if (x.comp.roots.Count > x.rootsCount) x.comp.roots.RemoveRange(x.rootsCount, x.comp.roots.Count - x.rootsCount);
            // A killed test colonist gave the world's colonists "colonist died" memories (and the like): the ones that came after the
            // fixture go.
            foreach (KeyValuePair<Pawn, HashSet<Thought_Memory>> kv in x.memories)
            {
                if (kv.Key.Discarded || kv.Key.needs?.mood == null) continue;
                MemoryThoughtHandler handler = kv.Key.needs.mood.thoughts.memories;
                foreach (Thought_Memory m in handler.Memories.Where(m => !kv.Value.Contains(m)).ToList()) handler.RemoveMemory(m);
            }
        }

        private static void ARestoreRelations(Faction f, Faction e, (int baseGoodwill, FactionRelationKind kind)[] values)
        {
            FactionRelation[] relations = { f.RelationWith(Faction.OfPlayer), Faction.OfPlayer.RelationWith(f), f.RelationWith(e), e.RelationWith(f) };
            for (int i = 0; i < relations.Length; i++)
            {
                relations[i].baseGoodwill = values[i].baseGoodwill;
                relations[i].kind = values[i].kind;
            }
        }

        /// <summary>What the cases changed, as it was.</summary>
        private static void ARestore(AX x)
        {
            ARestoreRelations(x.f, x.e, x.relations);
            foreach (Map m in Find.Maps) m.attackTargetsCache.Notify_FactionHostilityChanged(Faction.OfPlayer, x.f);
            foreach ((object target, Dictionary<System.Reflection.FieldInfo, object> fields) o in x.objects)
                foreach (KeyValuePair<System.Reflection.FieldInfo, object> kv in o.fields) kv.Key.SetValue(o.target, kv.Value);
            foreach ((CompSettlementLife life, float[] stock) s in x.stocks) s.life.stock = (float[])s.stock.Clone();
            foreach ((Grievance g, float amount) g in x.grievances) g.g.amount = g.amount;
            x.fs.grievances.RemoveAll(g => !x.grievances.Any(o => o.g == g));
            x.es.grievances.RemoveAll(g => !x.eGrievances.Any(o => o.g == g));
            foreach ((Grievance g, float amount) g in x.eGrievances) g.g.amount = g.amount;
            if (x.t.Faction != x.tOwner && !x.t.Destroyed) x.t.SetFaction(x.tOwner);
            foreach (CompSettlementLife s in x.fs.settlements) SettlementEconomy.RecomputeProfile(s);
            // The world's own pending age splits stay (clearing them all would lose one the world queued).
            List<int> splits = x.comp.pendingSplits;
            splits.Clear();
            splits.AddRange(x.splits);
            AStatsSet(x.stats);
            Find.StoryWatcher.statsRecord.colonistsKilled = x.colonistsKilled;
            x.comp.chronicle.Restore(x.chronicle);
            if (x.comp.deeds.Count > x.deeds) x.comp.deeds.RemoveRange(x.deeds, x.comp.deeds.Count - x.deeds);
            LivingWorldMod.Stored.abroad = x.setting;
            LivingWorldMod.Stored.sieges = x.sieges;
            x.comp.preparedForRemoval = x.prepared;
            SimClock.Restore(x.clock);
            Battle.TestNoFall = x.noFall;
            Battle.TestFall = x.fall;
            Mercenaries.TestOutcome = x.outcome;
            Abroad.TestColonyTech = x.colonyTech;
            Abroad.TestAlwaysInTime = x.alwaysInTime;
            Abroad.TestNoSpare = x.noSpare;
            CaravanEta.TestUnreachable = x.unreachable;
        }

        /// <summary>A step of the clean-up: a throw is reported and never stops the steps after it.</summary>
        private static void ASafe(string id, System.Action step)
        {
            try
            {
                step();
            }
            catch (System.Exception e)
            {
                problems.Add($"{id}: clean-up threw {e.GetType().Name}: {e.Message}");
                Log.Message($"{AT}{id}: clean-up threw {e}");
            }
        }

        /// <summary>Everything a case made is gone and everything it changed is as it was, whichever step throws.</summary>
        private static void AFinish(AX x, string id)
        {
            ASafe(id, () => AClean(x));
            ASafe(id, () => ARestore(x));
            ASafe(id, () => AGoodwill(x, 60, false));
        }

        private static void ACase(AX x, string id, System.Action body)
        {
            ASafe(id, () => AClean(x));
            try
            {
                body();
                aCases++;
            }
            catch (ASkip s)
            {
                aCases++;
                Log.Message($"{AT}{id}: SKIP ({s.Message})");
            }
            catch (System.Exception e)
            {
                problems.Add($"{id}: threw {e.GetType().Name}: {e.Message}");
                Log.Message($"{AT}{id}: threw {e}");
            }
            finally
            {
                AFinish(x, id);
            }
        }

        // ---- Pieces ----

        /// <summary>A fresh adult colonist near the map's centre with the skills asked for (the colony's own colonists stay: one of them is
        /// always spare).</summary>
        private static Pawn AGen(AX x, System.Action<Pawn> set = null, bool violent = false, params SkillDef[] enabled)
        {
            int unfit = 0, refused = 0;
            for (int i = 0; i < 60; i++)
            {
                Pawn p = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true,
                                                                              canGeneratePawnRelations: false));
                if (p.skills == null || p.needs?.mood == null || (violent && p.WorkTagIsDisabled(WorkTags.Violent)) || enabled.Any(s => p.skills.GetSkill(s).TotallyDisabled))
                {
                    unfit++;
                    p.Discard(silentlyRemoveReferences: true);
                    continue;
                }
                if (!CellFinder.TryFindRandomCellNear(x.map.Center, x.map, 12, c => c.Standable(x.map), out IntVec3 cell)) cell = x.map.Center;
                GenSpawn.Spawn(p, cell, x.map);
                // One who could not go (an old wound, a bad start) is not what the cases ask for.
                if (!Abroad.CanSend(p, violent))
                {
                    refused++;
                    p.DeSpawn();
                    p.Discard(silentlyRemoveReferences: true);
                    continue;
                }
                set?.Invoke(p);
                x.pawns.Add(p);
                return p;
            }
            // Never a SKIP: a CanSend (or CanTravel) that refuses everyone must fail the run, not hide every case behind a skip.
            throw new System.Exception($"no colonist who can go in 60 tries (Abroad.CanSend refused {refused}, without the skills asked for {unfit})");
        }

        private static void ASkills(Pawn p, int intellectual = -1, int crafting = -1, int shooting = -1, int melee = -1)
        {
            void Set(SkillDef d, int level, Passion passion = Passion.Minor)
            {
                if (level < 0) return;
                SkillRecord r = p.skills.GetSkill(d);
                r.Level = level;
                r.xpSinceLastLevel = 0f;
                r.passion = passion;
            }
            Set(SkillDefOf.Intellectual, intellectual);
            Set(SkillDefOf.Crafting, crafting);
            Set(SkillDefOf.Shooting, shooting);
            Set(SkillDefOf.Melee, melee);
        }

        /// <summary>A colonist who cannot fight (the world's backstories make some).</summary>
        private static Pawn APacifist(AX x)
        {
            bool made = false;
            for (int i = 0; i < 600; i++)
            {
                Pawn p = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true,
                                                                              canGeneratePawnRelations: false));
                if (p.skills == null || p.needs?.mood == null || !p.WorkTagIsDisabled(WorkTags.Violent))
                {
                    p.Discard(silentlyRemoveReferences: true);
                    continue;
                }
                if (!CellFinder.TryFindRandomCellNear(x.map.Center, x.map, 12, c => c.Standable(x.map), out IntVec3 cell)) cell = x.map.Center;
                GenSpawn.Spawn(p, cell, x.map);
                // One who could not go for another reason (the flu, an old wound) is not what a sending case asks for.
                if (!Abroad.CanSend(p, false))
                {
                    made = true;
                    p.DeSpawn();
                    p.Discard(silentlyRemoveReferences: true);
                    continue;
                }
                x.pawns.Add(p);
                return p;
            }
            // The row's own precondition is a world with such a backstory; pacifists that CanSend refuses are a failure, not a SKIP.
            if (made) throw new System.Exception("colonists who cannot fight were made, and Abroad.CanSend refused every one");
            throw new ASkip("no colonist who cannot fight");
        }

        private static Pawn ATeacher(AX x, int level = 8, int crafting = 3) =>
            AGen(x, p => ASkills(p, intellectual: level, crafting: crafting), false, SkillDefOf.Intellectual, SkillDefOf.Crafting);

        private static Pawn AFighter(AX x, int shooting, params SkillDef[] also) =>
            AGen(x, p => ASkills(p, shooting: shooting, melee: 0), true, new[] { SkillDefOf.Shooting, SkillDefOf.Melee }.Concat(also).ToArray());

        private static void ARoot(AX x, Pawn p, Settlement town) =>
            x.comp.roots.Add(new PawnRoot { pawn = p, settlementId = town.ID, settlementName = town.Label, factionId = town.Faction.loadID });

        private static WorldParty ABand(AX x, Settlement from, Settlement to, float strength = 100f)
        {
            WorldParty b = WorldParty.Launch(LWPartyDefOf.LW_WarBand, x.e, from, to);
            b.strength = strength;
            x.bands.Add(b);
            return b;
        }

        private static TechLevel ATech(AX x, int delta) => (TechLevel)Mathf.Clamp((int)KnowHow.Effective(x.f) + delta, (int)TechLevel.Animal, (int)TechLevel.Archotech);

        /// <summary>How many places hold the pawn (or its corpse) — a map, the world's pawns (caravans too), a party's stock —
        /// exactly one, always.</summary>
        private static int AHolders(Pawn p)
        {
            int n = p.Spawned || (p.Corpse?.Spawned ?? false) ? 1 : 0;
            // Vanilla keeps a dead pawn in the world's lists while its corpse exists: the corpse is where it is then.
            if (Find.WorldPawns.Contains(p) && (!p.Dead || p.Corpse == null)) n++;
            foreach (WorldParty w in WorldParty.All)
                if (w.GetDirectlyHeldThings() is ThingOwner o && (o.Contains(p) || (p.Corpse != null && o.Contains(p.Corpse)))) n++;
            return n;
        }

        /// <summary>The party stands at its goal and its worker is asked to arrive (as the party's own step does).</summary>
        private static bool AStep(WorldParty p)
        {
            if (p.Destination is WorldObject d && d.Spawned) p.Tile = d.Tile;
            return p.kind.Worker.ArrivedAtDestination(p);
        }

        /// <summary>The party is home: its worker's arrival, then the party goes (as <c>Arrive</c> does).</summary>
        private static void AHome(AX x, WorldParty p)
        {
            p.Tile = x.map.Tile;
            p.kind.Worker.ArrivedHome(p);
            p.Disband();
        }

        private static WorldParty AOf(Pawn p) => WorldParty.All.FirstOrDefault(w => !w.Destroyed && Abroad.Is(w) && w.Passengers.Contains(p));

        /// <summary>Sends a colonist and brings the party to the town: the first arrival has been seen.</summary>
        private static WorldParty AArrived(AX x, Pawn p, Settlement town, EnvoyMission m, WorldParty band = null)
        {
            WorldParty party = Abroad.Send(p, town, m, band);
            if (party == null) throw new System.Exception($"Send({p.LabelShort}, {m}) returned null (can send {Abroad.CanSend(p, m == EnvoyMission.PlayerHomeguard)}, spare {Abroad.Spare(p)}, active {Abroad.Active}, town {town.Spawned}, offer '{Abroad.Offer(town).cannot}')");
            AStep(party);
            return party;
        }

        private static string AText(string key, params NamedArgument[] args) => key.Translate(args).Resolve();

        /// <summary>A message as the game stores it: the translation as a plain string (the same conversion Messages gets), first letter
        /// capital.</summary>
        private static string AMsg(string key, params NamedArgument[] args) => ((string)key.Translate(args)).CapitalizeFirst();

        private static bool ASaid(string raw)
        {
            bool said = AMessages(raw) > 0;
            if (!said) Log.Message($"{AT}message not found: '{raw}' among: " + string.Join(" | ", AccessTools.StaticFieldRefAccess<List<Message>>(typeof(Messages), "liveMessages").Select(m => m.text)));
            return said;
        }

        private static int AMessages(string raw) =>
            AccessTools.StaticFieldRefAccess<List<Message>>(typeof(Messages), "liveMessages").Count(m => m.text == raw);

        /// <summary>The letters of the case. Ideology's own about its roles and rituals are none of them: a third believer among the cases' colonists sends two.</summary>
        private static List<Letter> ANewLetters(AX x) => Find.LetterStack.LettersListForReading.Where(l => !x.letters.Contains(l) && !AIdeoLetter(l)).ToList();

        private static bool AIdeoLetter(Letter l) => ModsConfig.IdeologyActive
            && new[] { "LetterLabelRoleActive", "LetterLabelRoleInactive", "LetterTitleObligationsActivated", "LetterTitleObligationsDeactivated" }
                .Any(k => l.Label.Resolve().Contains(k.Translate("").Resolve().Trim()));

        private static List<Thought_Memory> AMemories(Pawn p, ThoughtDef def) => p.needs.mood.thoughts.memories.Memories.Where(m => m.def == def).ToList();

        private static bool AHasMemory(Pawn p, ThoughtDef def) => p.needs?.mood?.thoughts.memories.GetFirstMemoryOfDef(def) != null;

        /// <summary>The experience of a stay, written out (not <see cref="Abroad.LearnXp"/>): a day's worth with the gap's step, the flat
        /// bonus for a full stay, the learning stats.</summary>
        private static float ALearnXp(Pawn p, SkillDef skill, int gap, float days, bool full)
        {
            float xp = Tuning.T.abroadLearnXpPerDay * days * (1f + 0.25f * (gap - 1)) + (full ? Tuning.T.abroadLearnXpFlat : 0f);
            xp *= p.GetStatValue(StatDefOf.GlobalLearningFactor);
            if (skill == SkillDefOf.Animals) xp *= p.GetStatValue(StatDefOf.AnimalsLearningFactor);
            return xp;
        }

        private static float AXp(Pawn p, SkillDef d)
        {
            SkillRecord r = p.skills.GetSkill(d);
            float total = r.xpSinceLastLevel;
            for (int i = 0; i < r.levelInt; i++) total += SkillRecord.XpRequiredToLevelUpFrom(i);
            return total;
        }

        private static ChoiceLetter_CallHome ALetter(AX x, Pawn p, WorldParty band, Settlement town = null)
        {
            town ??= x.t;
            var l = (ChoiceLetter_CallHome)LetterMaker.MakeLetter(LWLetterDefOf.LW_CallHome);
            l.Label = "a";
            l.Text = "a";
            l.pawn = p;
            l.townId = town.ID;
            l.townName = town.Label;
            l.ownerId = town.Faction.loadID;
            l.bandId = band?.ID ?? -1;
            l.StartTimeout(GenDate.TicksPerDay);
            Find.LetterStack.ReceiveLetter(l);
            return l;
        }

        /// <summary>A guard of the colony at the town as the call home makes one: sent, and arrived.</summary>
        private static WorldParty AGuard(AX x, Pawn p, WorldParty band, Settlement town = null)
        {
            Abroad.TestAlwaysInTime = true;
            return AArrived(x, p, town ?? x.t, EnvoyMission.PlayerHomeguard, band);
        }

        // ---- The cases ----

        private static void AbroadChecks(LivingWorldComponent comp, Map map)
        {
            AX x = AFixture(comp, map);
            if (x == null)
            {
                problems.Add("abroad: no faction with two reachable towns that can learn, and a second faction to war on it");
                return;
            }
            aRan = true;
            // Colonists of the world who come from T or U would answer the calls: they are set aside while the cases run.
            List<PawnRoot> setAside = comp.roots.Where(r => r.settlementId == x.t.ID || r.settlementId == x.u.ID).ToList();
            try
            {
                comp.roots.RemoveAll(r => setAside.Contains(r));
                x.rootsCount = comp.roots.Count;
                Log.Message($"{AT}fixture: {x.f.Name} with {x.t.Label} (T) and {x.u.Label} (U), {x.e.Name} as the enemy, colony tech {Abroad.ColonyTech()}, {x.f.Name} knows {KnowHow.Effective(x.f)}");
                ACase(x, "a1", () => A1(x));
                ACase(x, "a2", () => A2(x));
                ATeachChain(x);
                ACase(x, "a6", () => A6(x));
                ACase(x, "a7", () => A7(x));
                ACase(x, "a8", () => A8(x));
                ACase(x, "a10", () => A10(x));
                ACase(x, "a11", () => A11(x));
                ACase(x, "a13", () => A13(x));
                ACase(x, "a14", () => A14(x));
                ACase(x, "a15", () => A15(x));
                ACase(x, "a16", () => A16(x));
                ACase(x, "a17", () => A17(x));
                ACase(x, "a18", () => A18(x));
                ACase(x, "a19", () => A19(x));
                ACase(x, "a20", () => A20(x));
                ACase(x, "a21", () => A21(x));
                ACase(x, "a22", () => A22(x));
                ACase(x, "a23", () => A23(x));
                ACase(x, "a24", () => A24(x));
            }
            finally
            {
                try
                {
                    AFinish(x, "abroad fixture");
                    ASafe("abroad fixture", () => ARestoreRelations(x.f, x.e, x.relations));
                    ASafe("abroad fixture", () =>
                    {
                        foreach (Map m in Find.Maps) m.attackTargetsCache.Notify_FactionHostilityChanged(Faction.OfPlayer, x.f);
                    });
                }
                finally
                {
                    // The world's own colonists rooted at T or U come back whatever else went wrong.
                    comp.roots.AddRange(setAside);
                }
            }
            Log.Message($"{AT}cases={aCases}/24 (a12 counts after the reload)");
        }

        /// <summary>The offer is pure.</summary>
        private static void A1(AX x)
        {
            Abroad.TestColonyTech = ATech(x, 1);
            AbroadOffer o = Abroad.Offer(x.t);
            AExpect("a1", o.kind == AbroadKind.Teach && o.gap == 1 && o.cannot == null, $"colony one age above: {o.kind} gap {o.gap} cannot '{o.cannot}'");
            (x.tl.sickKind, x.tl.sickSince) = (SickKind.Plague, SimClock.Now - 3 * GenDate.TicksPerDay);
            try { AExpect("a1", Abroad.Offer(x.t).kind == AbroadKind.None, "teaching offered behind shut gates"); }
            finally { Sickness.Clear(x.tl); }
            Abroad.TestColonyTech = ATech(x, -1);
            o = Abroad.Offer(x.t);
            AExpect("a1", o.kind == AbroadKind.Learn && o.gap == 1 && o.skill != null, $"colony one age below: {o.kind} gap {o.gap}");
            Abroad.TestColonyTech = KnowHow.Effective(x.f);
            o = Abroad.Offer(x.t);
            AExpect("a1", o.kind == AbroadKind.None && o.cannot == AText("LW_Abroad_SameAge", x.f.Name.Named("0")), $"colony as old as {x.f.Name}: {o.kind} '{o.cannot}'");
            Abroad.TestColonyTech = ATech(x, 1);
            AGoodwill(x, 10, false);
            o = Abroad.Offer(x.t);
            AExpect("a1", o.kind == AbroadKind.None && o.cannot == AText("LW_Abroad_Goodwill", x.f.Name.Named("0"), Tuning.T.abroadMinGoodwill.Named("1")), $"goodwill 10: {o.kind} '{o.cannot}'");
            AGoodwill(x, 60, true);
            AExpect("a1", !Abroad.Gizmos(x.tl).Any(), "a hostile faction's town has the gizmo");
            AGoodwill(x, 60, false);
            AExpect("a1", Abroad.Gizmos(x.tl).Count() == 1, "a friendly town has no gizmo");
            Abroad.TestColonyTech = null;
            Abroad.TestAlwaysInTime = false;
            AExpect("a1", Abroad.ColonyTech() >= Faction.OfPlayer.def.techLevel, $"colony tech {Abroad.ColonyTech()} is below its kind's {Faction.OfPlayer.def.techLevel}");
        }

        /// <summary>Who can go.</summary>
        private static void A2(AX x)
        {
            Abroad.TestColonyTech = ATech(x, 1);
            Pawn pacifist = APacifist(x);
            AExpect("a2", pacifist.WorkTagIsDisabled(WorkTags.Violent), "precondition: the pacifist can fight");
            AExpect("a2", Abroad.CanSend(pacifist, false) && !Abroad.CanSend(pacifist, true), $"pacifist: teach/learn {Abroad.CanSend(pacifist, false)}, fight {Abroad.CanSend(pacifist, true)}");
            Pawn plain = AGen(x, null, true);
            AExpect("a2", Abroad.CanSend(plain, true), "precondition: a plain colonist cannot go");
            plain.drafter.Drafted = true;
            AExpect("a2", !Abroad.CanSend(plain, false), "a drafted colonist can go");
            plain.drafter.Drafted = false;
            Pawn ill = AGen(x);
            ill.health.AddHediff(HediffMaker.MakeHediff(DefDatabase<HediffDef>.GetNamed("Flu"), ill));
            AExpect("a2", !Abroad.CanSend(ill, false), "a colonist with the flu can go");
            if (ModsConfig.IdeologyActive)
            {
                Pawn slave = AGen(x);
                slave.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Slave);
                AExpect("a2", !Abroad.CanSend(slave, false), "a slave can go");
            }
            Pawn child = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true, fixedBiologicalAge: 5f,
                fixedChronologicalAge: 5f, canGeneratePawnRelations: false));
            GenSpawn.Spawn(child, x.map.Center, x.map);
            x.pawns.Add(child);
            if (!child.DevelopmentalStage.Adult()) AExpect("a2", !Abroad.CanSend(child, false), "a child can go");
            if (ModsConfig.BiotechActive)
            {
                Pawn mother = AGen(x);
                mother.gender = Gender.Female;
                Hediff pregnancy = HediffMaker.MakeHediff(HediffDefOf.PregnantHuman, mother);
                mother.health.AddHediff(pregnancy);
                AExpect("a2", !Abroad.CanSend(mother, false), "a pregnant colonist can go");
            }
            else Log.Message($"{AT}a2: pregnancy SKIP (no Biotech)");
            Pawn lodger = AGen(x);
            Quest quest = Quest.MakeRaw();
            var part = new QuestPart_ExtraFaction { extraFaction = new ExtraFaction(x.f, ExtraFactionType.HomeFaction) };
            part.affectedPawns.Add(lodger);
            quest.AddPart(part);
            quest.SetInitiallyAccepted();
            Find.QuestManager.Add(quest);
            x.quests.Add(quest);
            AExpect("a2", lodger.IsQuestLodger() && !Abroad.CanSend(lodger, false), $"a quest lodger can go (lodger {lodger.IsQuestLodger()})");
            // Nobody to spare, and a teacher too young in the arts.
            Pawn teacher = ATeacher(x);
            Abroad.TestNoSpare = true;
            AExpect("a2", Abroad.Send(teacher, x.t, EnvoyMission.PlayerTeach) == null && teacher.Spawned, "with nobody to spare the teacher was sent");
            Abroad.TestNoSpare = false;
            Pawn novice = AGen(x, p => ASkills(p, intellectual: 5, crafting: 5), false, SkillDefOf.Intellectual, SkillDefOf.Crafting);
            AExpect("a2", Abroad.TeachLevel(novice) == 5, $"TeachLevel {Abroad.TeachLevel(novice)} of 5");
            AExpect("a2", Abroad.Send(novice, x.t, EnvoyMission.PlayerTeach) == null && novice.Spawned, "a teacher of level 5 was sent");
        }

        // ---- one trip, followed from the road to home ----

        private static Pawn aC;
        private static WorldParty aTrip;

        private static void ATeachChain(AX x)
        {
            ASafe("a3-a9", () => AClean(x));
            try
            {
                A3(x);
                aCases++;
                A4(x);
                aCases++;
                A5(x);
                aCases++;
                A9(x);
                aCases++;
            }
            catch (ASkip s)
            {
                aCases += 4;
                Log.Message($"{AT}a3-a9: SKIP ({s.Message})");
            }
            catch (System.Exception e)
            {
                problems.Add($"a3/a4/a5/a9: threw {e.GetType().Name}: {e.Message}");
                Log.Message($"{AT}a3/a4/a5/a9 threw {e}");
            }
            finally
            {
                aC = null;
                aTrip = null;
                AFinish(x, "a3-a9");
            }
        }

        /// <summary>Sending a teacher.</summary>
        private static void A3(AX x)
        {
            Abroad.TestColonyTech = ATech(x, 1);
            aC = ATeacher(x);
            ARoot(x, aC, x.t);
            aTrip = Abroad.Send(aC, x.t, EnvoyMission.PlayerTeach);
            if (aTrip == null)
            {
                problems.Add("a3: Send returned null");
                throw new ASkip("no trip");
            }
            AExpect("a3", aTrip.mission == (byte)EnvoyMission.PlayerTeach && aTrip.targetFactionId == x.f.loadID, $"mission {(EnvoyMission)aTrip.mission}, target {aTrip.targetFactionId}");
            AExpect("a3", aTrip.Passengers.Contains(aC) && !aC.Spawned && !Find.WorldPawns.Contains(aC), "the teacher is not held by the party alone");
            AExpect("a3", AHolders(aC) == 1, $"holders {AHolders(aC)}");
            AExpect("a3", PlayerDiplomacy.EnvoyTo(x.f) == null, "the colony's trip counts as an envoy to the faction");
            AbroadOffer busy = Abroad.Offer(x.u);
            AExpect("a3", busy.cannot == AText("LW_Abroad_Busy", x.f.Name.Named("0")), $"a second trip to the faction: '{busy.cannot}'");
        }

        /// <summary>The arrival only stays.</summary>
        private static void A4(AX x)
        {
            int goodwill = x.f.PlayerGoodwill;
            float progress = x.fs.techProgress;
            bool stays = !AStep(aTrip);
            int until = aTrip.lw_abroadUntil, since = aTrip.lw_abroadSince;
            AExpect("a4", stays && !aTrip.Destroyed && aTrip.phase == PartyPhase.Outbound, $"stays {stays}, destroyed {aTrip.Destroyed}, phase {aTrip.phase}");
            AExpect("a4", since == ANow && until == ANow + Tuning.T.abroadTeachDays * GenDate.TicksPerDay, $"since {since}, until {until} (now {ANow})");
            AExpect("a4", Mathf.Approximately(x.fs.techProgress, progress) && x.f.PlayerGoodwill == goodwill, $"progress {progress}->{x.fs.techProgress}, goodwill {goodwill}->{x.f.PlayerGoodwill} on arrival");
            AExpect("a4", !AStep(aTrip) && aTrip.lw_abroadUntil == until && aTrip.lw_abroadSince == since && aTrip.phase == PartyPhase.Outbound, "a second step changed the stay");
            AExpect("a4", !AHasMemory(aC, LWThoughtDefOf.LW_HomeHelped), "the home thought came before the teaching");
        }

        /// <summary>The end of the teaching.</summary>
        private static void A5(AX x)
        {
            Abroad.TestColonyTech = ATech(x, 2);
            x.fs.techProgress = 0f;
            x.fs.lw_lastTaughtTick = FactionState.Never;
            int goodwill = x.f.PlayerGoodwill;
            float fame = x.tl.fame;
            int taught = HChronicle(x.comp, "LW_ColonyTaught"), deeds = Legends.Of(x.comp, aC).Count;
            int letters = ANewLetters(x).Count;
            aTrip.lw_abroadUntil = ANow;
            AExpect("a5", !AStep(aTrip), "the stay's end destroyed the party");
            AExpect("a5", Mathf.Abs(x.fs.techProgress - 0.16f) < 1e-4f, $"progress {x.fs.techProgress} (expected 0.16)");
            AExpect("a5", x.f.PlayerGoodwill == goodwill + Tuning.T.abroadTeachGoodwill, $"goodwill {goodwill}->{x.f.PlayerGoodwill}");
            AExpect("a5", Mathf.Abs(x.tl.fame - Mathf.Clamp(fame + Tuning.T.abroadTeachFame, -1f, 1f)) < 1e-4f, $"fame {fame}->{x.tl.fame}");
            AExpect("a5", HChronicle(x.comp, "LW_ColonyTaught") == taught + 1, "no chronicle entry for the teaching");
            AExpect("a5", !x.comp.chronicle.PendingDigest.Contains(x.comp.chronicle.entries.FindLast(e => e.def == LWChronicleDefOf.LW_ColonyTaught)?.id ?? -1), "the digest tells the teaching again after its own letter");
            AExpect("a5", Legends.Of(x.comp, aC).Count == deeds + 1, "no deed");
            AExpect("a5", x.fs.lw_lastTaughtTick == ANow, $"lw_lastTaughtTick {x.fs.lw_lastTaughtTick}");
            AExpect("a5", aTrip.phase == PartyPhase.Returning, $"phase {aTrip.phase}");
            AExpect("a5", ANewLetters(x).Count == letters + 1, $"letters {letters}->{ANewLetters(x).Count}");
            AExpect("a5", !AHasMemory(aC, LWThoughtDefOf.LW_HomeHelped), "the home thought came before the walk home");
        }

        /// <summary>Home.</summary>
        private static void A9(AX x)
        {
            Abroad.TestColonyTech = null;
            aC.needs.food.CurLevelPercentage = 1f;
            aC.needs.rest.CurLevelPercentage = 1f;
            AHome(x, aTrip);
            AExpect("a9", aC.Spawned && aC.Map == x.map, "the teacher did not walk in");
            AExpect("a9", AHolders(aC) == 1, $"holders {AHolders(aC)}");
            AExpect("a9", aC.needs.food.CurLevelPercentage <= Tuning.T.abroadBackNeedMax + 1e-4f && aC.needs.rest.CurLevelPercentage <= Tuning.T.abroadBackNeedMax + 1e-4f,
                $"food {aC.needs.food.CurLevelPercentage}, rest {aC.needs.rest.CurLevelPercentage}");
            AExpect("a9", ASaid(AMsg("LW_Abroad_Back", aC.Named("PAWN"), x.t.Label.Named("TOWN"))), "no 'back' message");
            AExpect("a9", AHasMemory(aC, LWThoughtDefOf.LW_HomeHelped), "a teacher from the town did not feel they helped it");
        }

        /// <summary>The same faction waits.</summary>
        private static void A6(AX x)
        {
            Abroad.TestColonyTech = ATech(x, 1);
            x.fs.lw_lastTaughtTick = ANow;
            AbroadOffer o = Abroad.Offer(x.u);
            int wait = Tuning.T.abroadTeachCooldownDays * GenDate.TicksPerDay;
            AExpect("a6", o.kind == AbroadKind.None && o.cannot == AText("LW_Abroad_Cooldown", x.f.Name.Named("0"), wait.ToStringTicksToPeriod().Named("1")), $"just taught: {o.kind} '{o.cannot}'");
            int days = Tuning.T.abroadTeachCooldownDays;
            x.fs.lw_lastTaughtTick = ANow - (days - 1) * GenDate.TicksPerDay;
            o = Abroad.Offer(x.u);
            AExpect("a6", o.kind == AbroadKind.None && o.cannot == AText("LW_Abroad_Cooldown", x.f.Name.Named("0"), GenDate.TicksPerDay.ToStringTicksToPeriod().Named("1")), $"{days - 1} days later: {o.kind} '{o.cannot}'");
            x.fs.lw_lastTaughtTick = ANow - (days + 1) * GenDate.TicksPerDay;
            o = Abroad.Offer(x.u);
            AExpect("a6", o.kind == AbroadKind.Teach, $"{days + 1} days later: {o.kind} '{o.cannot}'");
        }

        /// <summary>The end rechecks, the amount is capped, an age is gained.</summary>
        private static void A7(AX x)
        {
            x.fs.lw_lastTaughtTick = FactionState.Never;
            x.fs.techProgress = 0f;
            // The gap closed while they taught.
            Abroad.TestColonyTech = ATech(x, 1);
            Pawn p = ATeacher(x);
            WorldParty trip = AArrived(x, p, x.t, EnvoyMission.PlayerTeach);
            Abroad.TestColonyTech = KnowHow.Effective(x.f);
            trip.lw_abroadUntil = ANow;
            int taught = HChronicle(x.comp, "LW_ColonyTaught");
            int goodwill = x.f.PlayerGoodwill;
            AStep(trip);
            AExpect("a7", x.fs.techProgress == 0f && x.f.PlayerGoodwill == goodwill && HChronicle(x.comp, "LW_ColonyTaught") == taught && x.fs.lw_lastTaughtTick == FactionState.Never,
                $"a closed gap still taught: progress {x.fs.techProgress}, goodwill {goodwill}->{x.f.PlayerGoodwill}");
            AExpect("a7", ANewLetters(x).Any(l => l.Label.Resolve() == AText("LW_Abroad_NothingLabel")), "no 'nothing left to teach' letter");
            AExpect("a7", trip.phase == PartyPhase.Returning, "the trip did not turn back");
            AHome(x, trip);
            // The cap: level 20 at a gap of two or more.
            Abroad.TestColonyTech = ATech(x, 3);
            if ((int)Abroad.ColonyTech() - (int)KnowHow.Effective(x.f) < 2) throw new ASkip("the faction is too near the top of the ages for a gap of two");
            Pawn master = AGen(x, q => ASkills(q, intellectual: 20, crafting: 3), false, SkillDefOf.Intellectual, SkillDefOf.Crafting);
            trip = AArrived(x, master, x.t, EnvoyMission.PlayerTeach);
            trip.lw_abroadUntil = ANow;
            x.fs.techProgress = 0f;
            AStep(trip);
            AExpect("a7", Mathf.Abs(x.fs.techProgress - Tuning.T.abroadTeachMax) < 1e-5f, $"a master's teaching: {x.fs.techProgress} (cap {Tuning.T.abroadTeachMax})");
            AHome(x, trip);
            // An age is gained.
            x.fs.lw_lastTaughtTick = FactionState.Never;
            Abroad.TestColonyTech = ATech(x, 2);
            Pawn third = ATeacher(x);
            trip = AArrived(x, third, x.t, EnvoyMission.PlayerTeach);
            trip.lw_abroadUntil = ANow;
            x.fs.techProgress = 0.95f;
            int bonus = x.fs.techBonus, gained = HChronicle(x.comp, "LW_KnowHowGained");
            AStep(trip);
            AExpect("a7", x.fs.techBonus == bonus + 1 && x.fs.techProgress == 0f, $"techBonus {bonus}->{x.fs.techBonus}, progress {x.fs.techProgress}");
            AExpect("a7", HChronicle(x.comp, "LW_KnowHowGained") == gained + 1, "no 'new age' entry");
            AHome(x, trip);
        }

        private static SkillDef AExpectedSkill(CompSettlementLife life)
        {
            switch (life.specialty?.defName)
            {
                case "LW_Food":
                case "LW_Drugs": return SkillDefOf.Plants;
                case "LW_Medicine": return SkillDefOf.Medicine;
                case "LW_Textiles":
                case "LW_Components":
                case "LW_Weapons":
                case "LW_Apparel": return SkillDefOf.Crafting;
                case "LW_Materials": return SkillDefOf.Mining;
                case "LW_Luxuries": return SkillDefOf.Artistic;
                case "LW_Animals": return SkillDefOf.Animals;
                default: return SkillDefOf.Intellectual;
            }
        }

        /// <summary>Learning (the clock is moved on: a stay that began days ago has a start above zero).</summary>
        private static void A8(AX x) => HAdvance(20 * GenDate.TicksPerDay, () => A8Body(x));

        private static void A8Body(AX x)
        {
            Abroad.TestColonyTech = TechLevel.Animal;
            SkillDef skill = AExpectedSkill(x.tl);
            AbroadOffer o = Abroad.Offer(x.t);
            AExpect("a8", o.kind == AbroadKind.Learn && o.skill == skill, $"offer {o.kind}, skill {o.skill?.defName} (expected {skill.defName}, specialty {x.tl.specialty?.defName})");
            Pawn p = AGen(x, q =>
            {
                SkillRecord r = q.skills.GetSkill(skill);
                r.Level = 4;
                r.xpSinceLastLevel = 0f;
                r.passion = Passion.Minor;
            }, false, skill);
            float xp0 = AXp(p, skill);
            WorldParty trip = Abroad.Send(p, x.t, EnvoyMission.PlayerLearn);
            if (trip == null) throw new System.Exception("Send learn returned null");
            AExpect("a8", trip.lw_abroadSkill == skill, $"the party studies {trip.lw_abroadSkill?.defName}");
            AExpect("a8", Mathf.Abs(AXp(p, skill) - xp0) < 0.5f, "experience changed on leaving");
            AStep(trip);
            AExpect("a8", Mathf.Abs(AXp(p, skill) - xp0) < 0.5f, "experience changed on arrival");
            trip.lw_abroadSince = ANow - 5 * GenDate.TicksPerDay;
            trip.lw_abroadUntil = trip.lw_abroadSince + Tuning.T.abroadLearnDays * GenDate.TicksPerDay;
            AStep(trip);
            AExpect("a8", Mathf.Abs(AXp(p, skill) - xp0) < 0.5f && trip.phase == PartyPhase.Outbound, "experience was granted before the end of the stay");
            trip.lw_abroadUntil = ANow;
            // Sickness shuts the gates: the student stays past the end of the stay, and the Region page counts the wait.
            (x.tl.sickKind, x.tl.sickSince) = (SickKind.Plague, SimClock.Now - 3 * GenDate.TicksPerDay);
            try
            {
                AStep(trip);
                int shut = Tuning.T.sickDays - 3;
                string held = Abroad.HeldAt(x.t, shut);
                Abroad.MatterText(trip, ANow, out _, out int free);
                AExpect("a8", trip.phase == PartyPhase.Outbound && held == AText("LW_Abroad_Held", p.Named("PAWN"), x.t.Label.Named("TOWN"), CountLabel.Days(shut).Named("DAYS")), $"held behind shut gates: phase {trip.phase}, '{held}'");
                AExpect("a8", free == ANow + shut * GenDate.TicksPerDay + trip.TicksToArrive(), $"the Region page expects the student back in {free - ANow} ticks");
            }
            finally { Sickness.Clear(x.tl); }
            AExpect("a8", Abroad.HeldAt(x.u, 1) == null, "somebody is held in a town without guests");
            AStep(trip);
            int gap = Mathf.Clamp((int)KnowHow.Effective(x.f) - (int)TechLevel.Animal, 1, 3);
            float xp = ALearnXp(p, skill, gap, Tuning.T.abroadLearnDays, true);
            AExpect("a8", Mathf.Abs(Abroad.LearnXp(p, skill, gap, Tuning.T.abroadLearnDays, true) - xp) < 0.5f, $"LearnXp {Abroad.LearnXp(p, skill, gap, Tuning.T.abroadLearnDays, true)} (expected {xp})");
            float expected = xp0 + xp * p.skills.GetSkill(skill).LearnRateFactor(true);
            AExpect("a8", Mathf.Abs(AXp(p, skill) - expected) <= 1f, $"experience {xp0}->{AXp(p, skill)} (expected {expected})");
            AExpect("a8", trip.phase == PartyPhase.Returning, $"phase {trip.phase}");
            float after = AXp(p, skill);
            AHome(x, trip);
            AExpect("a8", Mathf.Abs(AXp(p, skill) - after) < 0.5f, "experience changed on the way in");
            // The gates shut while the next one walks there: turned away, with that reason.
            Pawn late = AGen(x, q => q.skills.GetSkill(skill).Level = 4, false, skill);
            trip = Abroad.Send(late, x.t, EnvoyMission.PlayerLearn);
            if (trip == null) throw new System.Exception("the second Send learn returned null");
            (x.tl.sickKind, x.tl.sickSince) = (SickKind.Plague, SimClock.Now - 3 * GenDate.TicksPerDay);
            try { AStep(trip); }
            finally { Sickness.Clear(x.tl); }
            AExpect("a8", trip.phase == PartyPhase.Returning && ASaid(AMsg("LW_Abroad_GatesShut", late.Named("PAWN"), x.t.Label.Named("TOWN"))), $"turned away at shut gates: phase {trip.phase}");
            AHome(x, trip);
        }

        /// <summary>Cut short.</summary>
        private static void A10(AX x) => HAdvance(20 * GenDate.TicksPerDay, () => A10Body(x));

        private static void A10Body(AX x)
        {
            Abroad.TestColonyTech = TechLevel.Animal;
            SkillDef skill = AExpectedSkill(x.tl);
            Pawn p = AGen(x, q =>
            {
                SkillRecord r = q.skills.GetSkill(skill);
                r.Level = 4;
                r.xpSinceLastLevel = 0f;
                r.passion = Passion.Minor;
            }, false, skill);
            WorldParty trip = AArrived(x, p, x.t, EnvoyMission.PlayerLearn);
            trip.lw_abroadSince = ANow - 3 * GenDate.TicksPerDay;
            trip.lw_abroadUntil = trip.lw_abroadSince + Tuning.T.abroadLearnDays * GenDate.TicksPerDay;
            float xp0 = AXp(p, skill);
            AGoodwill(x, -80, true);
            AStep(trip);
            int gap = Mathf.Clamp((int)KnowHow.Effective(x.f) - (int)TechLevel.Animal, 1, 3);
            float expected = xp0 + ALearnXp(p, skill, gap, 3f, false) * p.skills.GetSkill(skill).LearnRateFactor(true);
            AExpect("a10", trip.phase == PartyPhase.Returning, $"the student stayed in a hostile town: {trip.phase}");
            AExpect("a10", Mathf.Abs(AXp(p, skill) - expected) <= 1f, $"experience {xp0}->{AXp(p, skill)} (expected {expected}, three days and no flat bonus)");
            AHome(x, trip);
            AGoodwill(x, 60, false);
            // A teacher whose host turned on the colony taught nothing.
            Abroad.TestColonyTech = ATech(x, 1);
            Pawn teacher = ATeacher(x);
            trip = AArrived(x, teacher, x.t, EnvoyMission.PlayerTeach);
            trip.lw_abroadSince = ANow - 3 * GenDate.TicksPerDay;
            trip.lw_abroadUntil = ANow + GenDate.TicksPerDay;
            float progress = x.fs.techProgress;
            int taught = HChronicle(x.comp, "LW_ColonyTaught");
            AGoodwill(x, -80, true);
            AStep(trip);
            AExpect("a10", trip.phase == PartyPhase.Returning && Mathf.Approximately(x.fs.techProgress, progress) && HChronicle(x.comp, "LW_ColonyTaught") == taught,
                $"a cut-short teaching: {trip.phase}, progress {progress}->{x.fs.techProgress}");
            AHome(x, trip);
            AGoodwill(x, 60, false);
            // The destination removed: the party that stays learns of it.
            Abroad.TestColonyTech = TechLevel.Animal;
            x.fs.lw_lastTaughtTick = FactionState.Never;
            Pawn third = AGen(x, q =>
            {
                SkillRecord r = q.skills.GetSkill(skill);
                r.Level = 4;
                r.passion = Passion.Minor;
            }, false, skill);
            ARoot(x, third, x.u); // they come from another town than the one they study in
            trip = AArrived(x, third, x.t, EnvoyMission.PlayerLearn);
            trip.lw_abroadSince = ANow - 3 * GenDate.TicksPerDay;
            string studied = "LW_Deed_Learned".Translate(x.t.Label, skill.label).Resolve();
            trip.destinationId = 987654;
            try
            {
                // Through the party's worker, as the party's own step does (the routing in Envoys.cs).
                trip.kind.Worker.DestinationLost(trip);
            }
            catch (System.Exception e)
            {
                problems.Add("a10: DestinationLost threw " + e.GetType().Name);
            }
            AExpect("a10", trip.phase == PartyPhase.Returning, $"the goal gone: {trip.phase}");
            AExpect("a10", Legends.Of(x.comp, third).Any(d => d.text == studied), $"no deed '{studied}' among: {string.Join(" | ", Legends.Of(x.comp, third).Select(d => d.text))}");
            AHome(x, trip);
            // A route lost before arrival says nothing against the town; a town that is gone is named as the reason.
            Abroad.TestColonyTech = ATech(x, 1);
            x.fs.lw_lastTaughtTick = FactionState.Never;
            Pawn waiting = ATeacher(x);
            WorldParty waitingTrip = Abroad.Send(waiting, x.t, EnvoyMission.PlayerTeach);
            if (waitingTrip == null) throw new System.Exception("Send returned null for the route-loss case");
            string turned = AMsg("LW_Abroad_WayBlocked", waiting.Named("PAWN"), x.t.Label.Named("TOWN"));
            int said = AMessages(turned);
            Abroad.DestinationLost(waitingTrip);
            AExpect("a10", waitingTrip.phase == PartyPhase.Returning && AMessages(turned) == said + 1,
                $"route loss before arrival: {waitingTrip.phase}, message '{turned}'");
            AHome(x, waitingTrip);
        }

        /// <summary>Guard: no home to walk into.</summary>
        private static void A11(AX x)
        {
            Abroad.TestColonyTech = TechLevel.Animal;
            SkillDef skill = AExpectedSkill(x.tl);
            Pawn p = AGen(x, q => q.skills.GetSkill(skill).Level = 4, false, skill);
            WorldParty trip = AArrived(x, p, x.t, EnvoyMission.PlayerLearn);
            trip.originId = -1;
            trip.lw_abroadUntil = ANow;
            int letters = ANewLetters(x).Count;
            AStep(trip);
            Caravan caravan = p.GetCaravan();
            if (caravan != null) x.caravans.Add(caravan);
            AExpect("a11", trip.Destroyed, "a trip with no home was not removed");
            AExpect("a11", caravan != null && caravan.IsPlayerControlled && !p.Dead && !p.Destroyed, $"caravan {caravan != null}, dead {p.Dead}");
            AExpect("a11", AHolders(p) == 1, $"holders {AHolders(p)}");
            AExpect("a11", ANewLetters(x).Any(l => l.Label.Resolve() == AText("LW_PartyStrandedLabel")), "no 'stranded' letter");
        }

        /// <summary>Removal.</summary>
        private static void A13(AX x)
        {
            // The removal hook acts on every player party that carries pawns and every call letter, the world's own too: the world must
            // have none.
            if (x.partiesBefore.Any(w => !w.Destroyed && w.Faction == Faction.OfPlayer && w.Passengers.Any()) || x.letters.OfType<ChoiceLetter_CallHome>().Any())
                throw new System.Exception("the world has colonists away or calls of its own, which the removal hook would act on as well");
            Abroad.TestColonyTech = TechLevel.Animal;
            SkillDef skill = AExpectedSkill(x.tl);
            Pawn p = AGen(x, q => q.skills.GetSkill(skill).Level = 4, false, skill);
            WorldParty trip = Abroad.Send(p, x.t, EnvoyMission.PlayerLearn);
            if (trip == null) throw new System.Exception("Send returned null");
            Pawn fighter = AFighter(x, 6);
            WorldParty merc = Mercenaries.Hire(fighter, x.f, x.t, 100);
            if (merc == null) throw new System.Exception("Hire returned null");
            merc.silver = 100f;
            Pawn guest = AFighter(x, 5);
            ChoiceLetter_CallHome letter = ALetter(x, guest, null);
            int silver = Demands.ColonySilver(x.map);
            try
            {
                Abroad.Notify_PreparedForRemoval(x.comp);
                AExpect("a13", p.Spawned && fighter.Spawned, $"home: teacher {p.Spawned}, mercenary {fighter.Spawned}");
                AExpect("a13", AHolders(p) == 1 && AHolders(fighter) == 1, $"holders {AHolders(p)}/{AHolders(fighter)}");
                AExpect("a13", Demands.ColonySilver(x.map) == silver + 100, $"silver {silver}->{Demands.ColonySilver(x.map)}");
                AExpect("a13", trip.Destroyed && merc.Destroyed, "the parties were not removed");
                AExpect("a13", letter.answered && !AHasMemory(guest, LWThoughtDefOf.LW_CallHomeRefused), "the open call was not answered, or cost a thought");
                Find.LetterStack.RemoveLetter(letter);
                AExpect("a13", !AHasMemory(guest, LWThoughtDefOf.LW_CallHomeRefused), "removing the answered letter cost a thought");
            }
            finally
            {
                // Only the silver the hook placed (the case may have thrown before it, or the hook may have placed none).
                int placed = Demands.ColonySilver(x.map) - silver;
                if (placed > 0) Demands.TakeColonySilver(x.map, placed);
            }
        }

        /// <summary>The call.</summary>
        private static void A14(AX x)
        {
            Pawn r = AFighter(x, 12), r2 = AFighter(x, 5, AExpectedSkill(x.ul));
            ARoot(x, r, x.t);
            ARoot(x, r2, x.t);
            Abroad.TestAlwaysInTime = true;
            LivingWorldMod.Stored.sieges = true;
            WorldParty band = ABand(x, x.eTown, x.t);
            int calls = Abroad.StatCalls, rooted = Abroad.StatThreatsRooted;
            ulong rand = ARand();
            Abroad.Notify_Threat(band, x.tl);
            AExpect("a14", ARand() == rand, "the call drew a random number");
            List<ChoiceLetter_CallHome> letters = ANewLetters(x).OfType<ChoiceLetter_CallHome>().ToList();
            AExpect("a14", letters.Count == 1 && letters[0].pawn == r, $"letters {letters.Count}, for {letters.FirstOrDefault()?.pawn?.LabelShort} (expected {r.LabelShort})");
            AExpect("a14", letters.Single().OfferText.Resolve().Contains(FighterRisk.For(r).Defeat.Chances.Resolve()), "the call omits the risk of defeat");
            AExpect("a14", band.lw_calledHome && Abroad.StatCalls == calls + 1 && Abroad.StatThreatsRooted == rooted + 1, $"flag {band.lw_calledHome}, calls {Abroad.StatCalls - calls}, rooted {Abroad.StatThreatsRooted - rooted}");
            Abroad.Notify_Threat(band, x.tl);
            AExpect("a14", ANewLetters(x).OfType<ChoiceLetter_CallHome>().Count() == 1 && Abroad.StatCalls == calls + 1, "a flagged band called twice");
            foreach (ChoiceLetter_CallHome l in letters)
            {
                l.answered = true;
                Find.LetterStack.RemoveLetter(l);
            }
            // The colonist from the town cannot fight and the other is away: nobody to call.
            Pawn pacifist = APacifist(x);
            x.comp.roots.RemoveAll(q => q.pawn == r);
            ARoot(x, pacifist, x.t);
            Abroad.TestColonyTech = TechLevel.Animal;
            Abroad.Send(r2, x.u, EnvoyMission.PlayerLearn);
            AExpect("a14", AOf(r2) != null, $"precondition: the second colonist did not set out (offer '{Abroad.Offer(x.u).cannot}', {Abroad.Offer(x.u).kind})");
            WorldParty band2 = ABand(x, x.eTown, x.t);
            Abroad.Notify_Threat(band2, x.tl);
            AExpect("a14", !ANewLetters(x).OfType<ChoiceLetter_CallHome>().Any() && !band2.lw_calledHome, "a pacifist or an absent colonist was called");
            // Not reachable: too far to help, counted, and the camp would ask again.
            Abroad.TestColonyTech = null;
            x.comp.roots.RemoveAll(q => q.pawn == pacifist);
            ARoot(x, r, x.t);
            Abroad.TestAlwaysInTime = true;
            CaravanEta.TestUnreachable = true;
            WorldParty band3 = ABand(x, x.eTown, x.t);
            int far = Abroad.StatCallsTooFarMarch;
            Abroad.Notify_Threat(band3, x.tl);
            CaravanEta.TestUnreachable = false;
            AExpect("a14", !ANewLetters(x).OfType<ChoiceLetter_CallHome>().Any() && !band3.lw_calledHome && Abroad.StatCallsTooFarMarch == far + 1,
                $"an unreachable town: letters {ANewLetters(x).OfType<ChoiceLetter_CallHome>().Count()}, too far {Abroad.StatCallsTooFarMarch - far}");
            // No time: no sieges, so a band at the gates storms at once.
            Abroad.TestAlwaysInTime = false;
            LivingWorldMod.Stored.sieges = false;
            WorldParty band4 = ABand(x, x.eTown, x.t);
            band4.Tile = x.t.Tile;
            Abroad.Notify_Threat(band4, x.tl);
            AExpect("a14", !ANewLetters(x).OfType<ChoiceLetter_CallHome>().Any() && !band4.lw_calledHome, "a band at the gates with no siege window was too late to answer");
            // A town that is hostile to the colony is not defended.
            Abroad.TestAlwaysInTime = true;
            AGoodwill(x, -80, true);
            WorldParty band5 = ABand(x, x.eTown, x.t);
            Abroad.Notify_Threat(band5, x.tl);
            AExpect("a14", !ANewLetters(x).OfType<ChoiceLetter_CallHome>().Any() && !band5.lw_calledHome, "a hostile town was defended");
        }

        /// <summary>Go.</summary>
        private static void A15(AX x)
        {
            Pawn r = AFighter(x, 9);
            ARoot(x, r, x.t);
            Abroad.TestAlwaysInTime = true;
            WorldParty band = ABand(x, x.eTown, x.t);
            Abroad.Notify_Threat(band, x.tl);
            ChoiceLetter_CallHome letter = ANewLetters(x).OfType<ChoiceLetter_CallHome>().FirstOrDefault();
            if (letter == null) throw new System.Exception("no call letter");
            Abroad.TestNoSpare = true;
            AExpect("a15", Abroad.CannotGo(letter) == AText("LW_Travel_Last"), "last adult refusal");
            Abroad.TestNoSpare = false;
            AExpect("a15", Abroad.CannotGo(letter) == null, $"Go disabled: {Abroad.CannotGo(letter)}");
            Abroad.Go(letter);
            WorldParty party = AOf(r);
            AExpect("a15", party != null && party.mission == (byte)EnvoyMission.PlayerHomeguard && party.recordId == band.ID, $"party {party?.mission}, record {party?.recordId} (band {band.ID})");
            AExpect("a15", !r.Spawned && AHolders(r) == 1, $"held {!r.Spawned}, holders {AHolders(r)}");
            AExpect("a15", letter.answered, "Go did not answer the letter");
            // A call whose band is gone cannot be answered with a yes.
            Pawn r2 = AFighter(x, 4);
            WorldParty gone = ABand(x, x.eTown, x.t);
            ChoiceLetter_CallHome moot = ALetter(x, r2, gone);
            gone.Disband();
            AExpect("a15", Abroad.CannotGo(moot) == AText("LW_CallHome_Safe", x.t.Label.Named("0")), $"a call whose band is gone: '{Abroad.CannotGo(moot)}'");
            Abroad.Go(moot);
            AExpect("a15", r2.Spawned && AOf(r2) == null && !moot.answered, "Go sent a colonist for a threat that was over");
        }

        private static void ASeeded(int seed, System.Action body)
        {
            Rand.PushState(seed);
            try
            {
                body();
            }
            finally
            {
                Rand.PopState();
            }
        }

        /// <summary>The factor in the battle.</summary>
        private static void A16(AX x)
        {
            Battle.TestNoFall = true;
            x.tl.armsSupplied = 0f;
            AExpect("a16", Abroad.DefenceFactor(x.tl) == 1f, $"no guard: {Abroad.DefenceFactor(x.tl)}");
            ulong rand = ARand();
            Abroad.DefenceFactor(x.tl);
            AExpect("a16", ARand() == rand, "the factor drew a random number");
            Pawn g = AFighter(x, 8);
            ARoot(x, g, x.t);
            WorldParty band = ABand(x, x.eTown, x.t, 1f);
            Abroad.TestAlwaysInTime = true;
            WorldParty trip = Abroad.Send(g, x.t, EnvoyMission.PlayerHomeguard, band);
            if (trip == null) throw new System.Exception("Send returned null");
            AExpect("a16", trip.Passengers.Contains(g), "the guard is not held by the party");
            AExpect("a16", Abroad.DefenceFactor(x.tl) == 1f, "a guard on the road counts");
            // A teacher staying at the town does not count.
            Abroad.TestColonyTech = ATech(x, 1);
            Pawn teacher = ATeacher(x);
            WorldParty staying = AArrived(x, teacher, x.t, EnvoyMission.PlayerTeach);
            AExpect("a16", Abroad.DefenceFactor(x.tl) == 1f && staying.lw_abroadSince >= 0, "a staying teacher counts");
            Abroad.TestColonyTech = null;
            // The battle without a guard, then with one (the same dice, the same town).
            List<(System.Reflection.FieldInfo, object)> before = HValueFields(x.tl).Select(kv => (kv.Key, kv.Value)).ToList();
            float[] stock = (float[])x.tl.stock.Clone();
            void Reset()
            {
                foreach ((System.Reflection.FieldInfo fi, object v) in before) fi.SetValue(x.tl, v);
                x.tl.stock = (float[])stock.Clone();
                x.tl.armsSupplied = 0f;
            }
            ASeeded(4711, () => Battle.Resolve(x.e, x.eTown, x.tl, 1f));
            float plain = Battle.LastDefence;
            Reset();
            AStep(trip);
            float factor = Abroad.DefenceFactor(x.tl);
            AExpect("a16", Mathf.Abs(factor - 1.1f) < 1e-4f, $"an arrived guard of level 8: {factor}");
            Mercenaries.TestOutcome = 0;
            ASeeded(4711, () => Battle.Resolve(x.e, x.eTown, x.tl, 1f));
            AExpect("a16", plain > 0f && Mathf.Abs(Battle.LastDefence / plain - factor) < 1e-4f, $"defence {plain} -> {Battle.LastDefence} (factor {factor})");
            AExpect("a16", trip.lw_abroadBattle != AbroadBattle.None && !g.Dead && AHolders(g) == 1, $"battle {trip.lw_abroadBattle}, dead {g.Dead}, holders {AHolders(g)}");
            band.TurnBack();
            int letters = ANewLetters(x).Count;
            AStep(trip);
            AExpect("a16", trip.phase == PartyPhase.Returning && ANewLetters(x).Count == letters + 1, $"after the battle: {trip.phase}, letters {letters}->{ANewLetters(x).Count}");
            AHome(x, trip);
            // Two guards of level 20 are capped.
            Reset();
            Pawn a = AFighter(x, 20), b = AFighter(x, 20);
            ARoot(x, a, x.t);
            ARoot(x, b, x.t);
            WorldParty band2 = ABand(x, x.eTown, x.t, 1f);
            WorldParty ta = AGuard(x, a, band2), tb = AGuard(x, b, band2);
            AExpect("a16", Mathf.Abs(Abroad.DefenceFactor(x.tl) - 1.25f) < 1e-4f, $"two guards of level 20: {Abroad.DefenceFactor(x.tl)}");
            // The town taken: the guard's next step is the outcome of a fall (the town's loss may take the town itself).
            Reset();
            ASeeded(4712, () => Battle.Resolve(x.e, x.eTown, x.tl, 1e6f));
            AExpect("a16", ta.lw_abroadBattle == AbroadBattle.Fell && tb.lw_abroadBattle == AbroadBattle.Fell, $"battles {ta.lw_abroadBattle}/{tb.lw_abroadBattle}");
            band2.TurnBack();
            letters = ANewLetters(x).Count;
            Mercenaries.TestOutcome = 0;
            AStep(ta);
            AExpect("a16", ta.phase == PartyPhase.Returning && ANewLetters(x).Count == letters + 1 && ANewLetters(x).Last().Label.Resolve() == AText("LW_CallHome_FellLabel", x.t.Label.Named("0")), $"a fall: {ta.phase}, letter '{ANewLetters(x).LastOrDefault()?.Label}'");
            tb.destinationId = 987654;
            letters = ANewLetters(x).Count;
            Abroad.DestinationLost(tb);
            AExpect("a16", tb.phase == PartyPhase.Returning && ANewLetters(x).Count == letters + 1 && ANewLetters(x).Last().Label.Resolve() == AText("LW_CallHome_FellLabel", x.t.Label.Named("0")), $"a fall with the town gone: {tb.phase}, letter '{ANewLetters(x).LastOrDefault()?.Label}'");
            Reset();
        }

        private static void ABattle(Settlement town, bool attackerWon, Faction attacker, Faction owner)
        {
            var notify = AccessTools.Method(typeof(Abroad), nameof(Abroad.Notify_Battle),
                new[] { typeof(int), typeof(bool), typeof(Faction), typeof(Faction) });
            if (notify != null) notify.Invoke(null, new object[] { town.ID, attackerWon, attacker, owner });
            else Abroad.Notify_Battle(town.ID, attackerWon);
        }

        private static void AClearBattleParticipants(WorldParty party)
        {
            foreach (string name in new[] { "lw_battleAttacker", "lw_battleOwner", "lw_battleThreat" })
                typeof(WorldParty).GetField(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.SetValue(party, null);
        }

        /// <summary>The outcome.</summary>
        private static void A17(AX x)
        {
            Pawn r = AFighter(x, 8);
            ARoot(x, r, x.t);
            WorldParty band = ABand(x, x.eTown, x.t);
            WorldParty trip = AGuard(x, r, band);
            int goodwill = x.f.PlayerGoodwill;
            float fame = x.tl.fame;
            trip.secondFactionId = x.f.loadID;
            trip.targetFactionId = x.t.Faction.loadID;
            int storedAttacker = trip.secondFactionId, storedOwner = trip.targetFactionId;
            ABattle(x.t, false, band.Faction, x.t.Faction);
            AExpect("a17", trip.secondFactionId == storedAttacker && trip.targetFactionId == storedOwner, "the battle changed the saved mission factions");
            AExpect("a17", trip.lw_abroadBattle == AbroadBattle.Held, $"the battle: {trip.lw_abroadBattle}");
            AExpect("a17", x.f.PlayerGoodwill == goodwill && !AHasMemory(r, LWThoughtDefOf.LW_HomeHelped) && trip.phase == PartyPhase.Outbound, "the battle alone paid or sent them home");
            int defended = HChronicle(x.comp, "LW_ColonyDefended"), deeds = Legends.Of(x.comp, r).Count;
            int letters = ANewLetters(x).Count;
            Mercenaries.TestOutcome = 0;
            AStep(trip);
            AExpect("a17", Legends.Of(x.comp, r).Count == deeds + 1 && AHasMemory(r, LWThoughtDefOf.LW_HomeHelped), "no deed, or the colonist did not feel they helped");
            AExpect("a17", x.f.PlayerGoodwill == goodwill + Tuning.T.callHomeGoodwill && Mathf.Abs(x.tl.fame - Mathf.Clamp(fame + Tuning.T.callHomeFame, -1f, 1f)) < 1e-4f, $"goodwill {goodwill}->{x.f.PlayerGoodwill}, fame {fame}->{x.tl.fame}");
            AExpect("a17", HChronicle(x.comp, "LW_ColonyDefended") == defended + 1 && ANewLetters(x).Count == letters + 1 && trip.phase == PartyPhase.Returning, "no chronicle entry, letter, or return");
            ChronicleEntry defendedEntry = x.comp.chronicle.entries.LastOrDefault(e => e.def == LWChronicleDefOf.LW_ColonyDefended);
            string outcomeText = (ANewLetters(x).LastOrDefault() as ChoiceLetter)?.Text.Resolve() ?? "";
            AExpect("a17", defendedEntry?.factionB == x.t.Faction.loadID && defendedEntry.text.Contains(band.Faction.Name)
                && outcomeText.Contains(band.Faction.Name) && outcomeText.Contains(x.t.Faction.Name), "the outcome did not name the battle's actual attacker and owner");
            AHome(x, trip);
            Pawn unknown = AFighter(x, 8);
            ARoot(x, unknown, x.t);
            WorldParty unknownBand = ABand(x, x.eTown, x.t);
            WorldParty unknownTrip = AGuard(x, unknown, unknownBand);
            unknownTrip.secondFactionId = x.f.loadID;
            unknownTrip.targetFactionId = x.t.Faction.loadID;
            ABattle(x.t, false, unknownBand.Faction, x.t.Faction);
            AClearBattleParticipants(unknownTrip);
            Mercenaries.TestOutcome = 0;
            AStep(unknownTrip);
            ChronicleEntry unknownEntry = x.comp.chronicle.entries.LastOrDefault(e => e.def == LWChronicleDefOf.LW_ColonyDefended);
            string unknownChronicle = unknownEntry?.text ?? "";
            string unknownLetter = (ANewLetters(x).LastOrDefault() as ChoiceLetter)?.Text.Resolve() ?? "";
            AExpect("a17", unknownChronicle.Contains("the attackers") && unknownLetter.Contains("the attack was beaten back")
                && !unknownChronicle.Contains(unknownBand.Faction.Name) && !unknownLetter.Contains(unknownBand.Faction.Name),
                $"unknown participants were named: {unknownChronicle} / {unknownLetter}");
            AHome(x, unknownTrip);
            // A fall with a wound.
            Pawn w = AFighter(x, 8);
            ARoot(x, w, x.t);
            WorldParty band2 = ABand(x, x.eTown, x.t);
            WorldParty t2 = AGuard(x, w, band2);
            goodwill = x.f.PlayerGoodwill;
            fame = x.tl.fame;
            int hurt = w.health.hediffSet.hediffs.Count(h => h is Hediff_Injury);
            ABattle(x.t, true, band2.Faction, x.t.Faction);
            Mercenaries.TestOutcome = 1;
            letters = ANewLetters(x).Count;
            AStep(t2);
            AExpect("a17", t2.phase == PartyPhase.Returning && ANewLetters(x).Count == letters + 1 && ANewLetters(x).Last().Label.Resolve() == AText("LW_CallHome_FellLabel", x.t.Label.Named("0")),
                $"a fall with a wound: {t2.phase}, letter '{ANewLetters(x).LastOrDefault()?.Label}'");
            AExpect("a17", AHolders(w) == 1 && !w.Dead && w.health.hediffSet.hediffs.Count(h => h is Hediff_Injury) > hurt && !w.health.hediffSet.hediffs.Any(h => h.TendableNow()), "a fall with a wound left no untended wounds");
            AExpect("a17", x.f.PlayerGoodwill == goodwill && Mathf.Approximately(x.tl.fame, fame) && !AHasMemory(w, LWThoughtDefOf.LW_HomeHelped), $"a fall paid: goodwill {goodwill}->{x.f.PlayerGoodwill}");
            AHome(x, t2);
            // A fall with a death: the body comes home in the party.
            Pawn d = AFighter(x, 8);
            FighterChecks.Equip(d, "Gun_BoltActionRifle", "Apparel_FlakVest");
            var gun = d.equipment.Primary;
            var vest = d.apparel.WornApparel.Single();
            ARoot(x, d, x.t);
            WorldParty band3 = ABand(x, x.eTown, x.t);
            string atHome = FighterRisk.For(d).Chances.Resolve();
            WorldParty t3 = AGuard(x, d, band3);
            AExpect("a17", FighterRisk.For(d).Chances.Resolve() == atHome, "boarding changed the forecast");
            ABattle(x.t, true, band3.Faction, x.t.Faction);
            // An unsaved participant is absent after a reload; the letter must not use the stored factions.
            AClearBattleParticipants(t3);
            Mercenaries.TestOutcome = 2;
            AStep(t3);
            AExpect("a17", t3.phase == PartyPhase.Returning, $"a fall with a death: {t3.phase}");
            string neutralText = (ANewLetters(x).LastOrDefault() as ChoiceLetter)?.Text.Resolve() ?? "";
            AExpect("a17", neutralText.Contains("the town fell"), $"unknown battle participants were attributed: {neutralText}");
            AExpect("a17", d.Dead && t3.GetDirectlyHeldThings() is ThingOwner o && o.Any(t => t is Corpse c && c.InnerPawn == d), $"dead {d.Dead}, the corpse in the party");
            AExpect("a17", AHolders(d) == 1, $"holders {AHolders(d)}");
            AHome(x, t3);
            AExpect("a17", d.equipment.Primary == gun && d.apparel.WornApparel.Contains(vest), "the weapon or armour was lost");
            AExpect("a17", d.Corpse != null && d.Corpse.Spawned && AHolders(d) == 1, $"the body did not come home (spawned {d.Corpse?.Spawned}, holders {AHolders(d)})");
        }

        /// <summary>The danger passed.</summary>
        private static void A18(AX x)
        {
            Pawn r = AFighter(x, 8);
            ARoot(x, r, x.t);
            WorldParty band = ABand(x, x.eTown, x.t);
            WorldParty trip = AGuard(x, r, band);
            band.Disband();
            int goodwill = x.f.PlayerGoodwill, deeds = Legends.Of(x.comp, r).Count;
            AStep(trip);
            AExpect("a18", trip.phase == PartyPhase.Returning && ASaid(AMsg("LW_CallHome_BandUnavailable", r.Named("PAWN"), x.t.Label.Named("TOWN"))), $"the band gone: {trip.phase}");
            AExpect("a18", x.f.PlayerGoodwill == goodwill && Legends.Of(x.comp, r).Count == deeds, "a missing band was rewarded");
            AHome(x, trip);
            // The town changed hands.
            Faction other = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(o => o != x.f && o != x.e && !o.IsPlayer && !o.Hidden && !o.HostileTo(Faction.OfPlayer) && o.HasGoodwill);
            if (other != null)
            {
                Pawn s = AFighter(x, 8);
                WorldParty band2 = ABand(x, x.eTown, x.t);
                WorldParty t2 = AGuard(x, s, band2);
                int gF = x.f.PlayerGoodwill, gO = other.PlayerGoodwill, dS = Legends.Of(x.comp, s).Count;
                x.t.SetFaction(other);
                AStep(t2);
                x.t.SetFaction(x.tOwner);
                AExpect("a18", t2.phase == PartyPhase.Returning && ASaid(AMsg("LW_CallHome_TownInvalid", s.Named("PAWN"), x.t.Label.Named("TOWN"))), $"another owner: {t2.phase}");
                AExpect("a18", x.f.PlayerGoodwill == gF && other.PlayerGoodwill == gO && Legends.Of(x.comp, s).Count == dS, "a town that changed hands was defended and rewarded");
                AHome(x, t2);
            }
            else Log.Message($"{AT}a18: owner changed SKIP (no other friendly faction)");
            // Out of time.
            Pawn q = AFighter(x, 8);
            WorldParty band3 = ABand(x, x.eTown, x.t);
            WorldParty t3 = AGuard(x, q, band3);
            t3.lw_abroadUntil = ANow - 1;
            int gT = x.f.PlayerGoodwill, dQ = Legends.Of(x.comp, q).Count;
            AStep(t3);
            AExpect("a18", t3.phase == PartyPhase.Returning && ASaid(AMsg("LW_CallHome_TimeUp", q.Named("PAWN"), x.t.Label.Named("TOWN"))), $"out of time: {t3.phase}");
            AExpect("a18", x.f.PlayerGoodwill == gT && Legends.Of(x.comp, q).Count == dQ, "a guard out of time was rewarded");
            AHome(x, t3);
        }

        /// <summary>Silence is refusal.</summary>
        private static void A19(AX x)
        {
            Pawn r = AFighter(x, 8);
            WorldParty band = ABand(x, x.eTown, x.t);
            ChoiceLetter_CallHome l = ALetter(x, r, band);
            Abroad.TestAlwaysInTime = true;
            ThoughtDef refused = LWThoughtDefOf.LW_CallHomeRefused;
            Abroad.Refuse(l, false);
            AExpect("a19", AHasMemory(r, refused) && l.answered, "a refusal left no resentment");
            // The thought stacks to one, and a second gain renews the one there (its age goes back to 0): the same memory with its age kept
            // is no second gain.
            Thought_Memory first = AMemories(r, refused).FirstOrDefault();
            if (first != null) first.age = 5000;
            Find.LetterStack.RemoveLetter(l);
            List<Thought_Memory> now = AMemories(r, refused);
            AExpect("a19", now.Count == 1 && now[0] == first && first.age == 5000, $"an answered letter's removal resented again (memories {now.Count}, same {now.FirstOrDefault() == first}, age {now.FirstOrDefault()?.age})");
            r.needs.mood.thoughts.memories.RemoveMemoriesOfDef(refused);
            // A letter that timed out.
            ChoiceLetter_CallHome t = ALetter(x, r, band);
            t.disappearAtTick = ANow - 1;
            string silence = AMsg("LW_CallHome_Silence", r.Named("PAWN"), x.t.Label.Named("TOWN"));
            int said = AMessages(silence);
            Abroad.HourlyTick(x.comp);
            AExpect("a19", !Find.LetterStack.LettersListForReading.Contains(t) && AHasMemory(r, LWThoughtDefOf.LW_CallHomeRefused), $"a timed-out letter: in the stack {Find.LetterStack.LettersListForReading.Contains(t)}, resented {AHasMemory(r, LWThoughtDefOf.LW_CallHomeRefused)}");
            AExpect("a19", AMessages(silence) == said + 1, "no 'not let go' message");
            List<Thought_Memory> timedOut = AMemories(r, refused);
            AExpect("a19", timedOut.Count == 1, $"a timed-out letter gave {timedOut.Count} memories (thought once)");
            if (timedOut.Count == 1) timedOut[0].age = 5000;
            Abroad.Refuse(t, true);
            AExpect("a19", AMessages(silence) == said + 1, "a second refusal said it again");
            List<Thought_Memory> twice = AMemories(r, refused);
            AExpect("a19", twice.Count == 1 && timedOut.Count == 1 && twice[0] == timedOut[0] && twice[0].age == 5000, $"a second refusal resented again (memories {twice.Count}, age {twice.FirstOrDefault()?.age})");
            r.needs.mood.thoughts.memories.RemoveMemoriesOfDef(refused);
            // A colonist who died.
            Pawn dead = AFighter(x, 8);
            ChoiceLetter_CallHome dl = ALetter(x, dead, band);
            dead.Kill(null);
            said = AMessages(AMsg("LW_CallHome_Silence", dead.Named("PAWN"), x.t.Label.Named("TOWN")));
            Abroad.HourlyTick(x.comp);
            AExpect("a19", !Find.LetterStack.LettersListForReading.Contains(dl) && AMessages(AMsg("LW_CallHome_Silence", dead.Named("PAWN"), x.t.Label.Named("TOWN"))) == said, "a dead colonist's letter stayed, or was refused aloud");
            // The band gone: a dismissal costs nothing.
            WorldParty gone = ABand(x, x.eTown, x.t);
            ChoiceLetter_CallHome ml = ALetter(x, r, gone);
            gone.Disband();
            Find.LetterStack.RemoveLetter(ml);
            AExpect("a19", !AHasMemory(r, LWThoughtDefOf.LW_CallHomeRefused), "dismissing a call that was over cost a thought");
            // The same, by the hour.
            WorldParty gone2 = ABand(x, x.eTown, x.t);
            ChoiceLetter_CallHome hl = ALetter(x, r, gone2);
            gone2.Disband();
            Abroad.HourlyTick(x.comp);
            AExpect("a19", !Find.LetterStack.LettersListForReading.Contains(hl) && !AHasMemory(r, LWThoughtDefOf.LW_CallHomeRefused) && hl.answered, "a call that was over was refused by the hour");
        }

        /// <summary>Guard: history, the setting and removal switch it all off.</summary>
        private static void A20(AX x)
        {
            Abroad.TestColonyTech = ATech(x, 1);
            // A fighter who could also teach (Intellectual 8, Crafting 3 as ATeacher makes one): the only thing in the way of the trip is
            // the switch.
            Pawn r = AGen(x, p => ASkills(p, intellectual: 8, crafting: 3, shooting: 8, melee: 0), true, SkillDefOf.Shooting, SkillDefOf.Melee, SkillDefOf.Intellectual, SkillDefOf.Crafting);
            ARoot(x, r, x.t);
            string off = AText("LW_Abroad_Off");
            void Silent(string why)
            {
                WorldParty band = ABand(x, x.eTown, x.t);
                Abroad.TestAlwaysInTime = true;
                int calls = Abroad.StatCalls;
                Abroad.Notify_Threat(band, x.tl);
                AExpect("a20", !ANewLetters(x).OfType<ChoiceLetter_CallHome>().Any() && !band.lw_calledHome && Abroad.StatCalls == calls, $"{why}: a call was made");
                Command g = Abroad.Gizmos(x.tl).FirstOrDefault() as Command;
                AExpect("a20", g != null && g.Disabled && g.disabledReason == off, $"{why}: the gizmo {(g == null ? "is missing" : g.Disabled ? "says '" + g.disabledReason + "'" : "is enabled")}");
                AExpect("a20", Abroad.Send(r, x.t, EnvoyMission.PlayerTeach) == null && r.Spawned, $"{why}: a trip was made");
                band.Disband();
                x.bands.Remove(band);
            }
            using (SimClock.History(-1)) Silent("in history");
            LivingWorldMod.Stored.abroad = false;
            Silent("with the setting off");
            LivingWorldMod.Stored.abroad = x.setting;
            x.comp.preparedForRemoval = true;
            Silent("prepared for removal");
            x.comp.preparedForRemoval = x.prepared;
            bool offSetting = AccessTools.StaticFieldRefAccess<LivingWorldSettings>(typeof(LivingWorldMod), "Off").abroad;
            AExpect("a20", !offSetting, "the settings of a save prepared for removal have colonists abroad on");
        }

        /// <summary>Guard: a colonist away keeps the game going.</summary>
        private static void A21(AX x)
        {
            Abroad.TestColonyTech = TechLevel.Animal;
            SkillDef skill = AExpectedSkill(x.tl);
            Pawn p = AGen(x, q => q.skills.GetSkill(skill).Level = 4, false, skill);
            WorldParty trip = Abroad.Send(p, x.t, EnvoyMission.PlayerLearn);
            if (trip == null) throw new System.Exception("Send returned null");
            Find.GameEnder.gameEnding = true;
            Patch_GameEnder_CheckOrUpdateGameOver.Postfix(Find.GameEnder);
            bool ending = Find.GameEnder.gameEnding;
            Find.GameEnder.gameEnding = false;
            AExpect("a21", !ending, "the game would end with a colonist abroad");
        }

        /// <summary>The Region page.</summary>
        private static void A22(AX x)
        {
            Pawn teacher = ATeacher(x), student = AGen(x), guard = AFighter(x, 8), merc = AFighter(x, 6);
            WorldParty Make(Pawn p, EnvoyMission m, Settlement town)
            {
                WorldParty party = WorldParty.Launch(LWPartyDefOf.LW_Envoy, Faction.OfPlayer, (Settlement)x.map.Parent, town);
                party.targetFactionId = town.Faction.loadID;
                party.mission = (byte)m;
                if (!party.Board(p)) throw new System.Exception("could not board");
                return party;
            }
            WorldParty teaching = Make(teacher, EnvoyMission.PlayerTeach, x.t);
            teaching.lw_abroadSince = ANow;
            teaching.lw_abroadUntil = ANow + 10 * GenDate.TicksPerDay;
            WorldParty learning = Make(student, EnvoyMission.PlayerLearn, x.u);
            WorldParty guarding = Make(guard, EnvoyMission.PlayerHomeguard, x.t);
            guarding.lw_abroadSince = ANow;
            guarding.lw_abroadUntil = ANow + 3 * GenDate.TicksPerDay;
            WorldParty hired = Mercenaries.Hire(merc, x.f, x.u, 100);
            List<Matter> rows = OpenMatters.Build(ANow);
            List<Matter> abroad = rows.Where(m => m.kind == MatterKind.Abroad).ToList();
            AExpect("a22", abroad.Count == 3, $"{abroad.Count} abroad rows of 3");
            string Row(Pawn p, string key, Settlement town) => AText(key, p.LabelShort.Named("PAWN"), town.Label.Named("TOWN"));
            AExpect("a22", abroad.Any(m => m.what == Row(teacher, "LW_Matter_AbroadTeach", x.t)), "no row for the teacher");
            AExpect("a22", abroad.Any(m => m.what == Row(student, "LW_Matter_AbroadGoing", x.u)), "no row for the student on the road");
            AExpect("a22", abroad.Any(m => m.what == Row(guard, "LW_Matter_AbroadGuard", x.t)), "no row for the guard");
            AExpect("a22", !rows.Any(m => m.kind == MatterKind.Envoy && (m.target.WorldObject == teaching || m.target.WorldObject == learning || m.target.WorldObject == guarding)), "an abroad party has an envoy row");
            AExpect("a22", hired != null && rows.Any(m => m.kind == MatterKind.Envoy && m.target.WorldObject == hired), "a mercenary has no envoy row");
        }

        /// <summary>An attack on the town that is open for this tick, as the hourly step writes one (no roll decides anything here).</summary>
        private static TownThreat AThreat(AX x, bool fight = false)
        {
            int now = Find.TickManager.TicksGame;
            TownThreatTuning t = TownThreats.TuningOf(TownThreatKind.Manhunters);
            int start = fight ? now - Mathf.RoundToInt((t.warnHours + 1f) * GenDate.TicksPerHour) : now;
            var r = new TownThreat
            {
                id = x.comp.NextId(), townId = x.t.ID, kind = TownThreatKind.Manhunters, animal = DefDatabase<PawnKindDef>.AllDefsListForReading.First(k => k.RaceProps?.Animal == true).defName,
                phase = fight ? TownThreatPhase.Fight : TownThreatPhase.Warning, startTick = start, fightTick = start + Mathf.RoundToInt(t.warnHours * GenDate.TicksPerHour),
                endTick = start + Mathf.RoundToInt((t.warnHours + t.fightHours) * GenDate.TicksPerHour),
            };
            (x.comp.lw_townThreats ??= new List<TownThreat>()).Add(r);
            return r;
        }

        /// <summary>Animals before the town: the call, the way there, the defence, how it ends (specs/town-threats.md, section 3).</summary>
        private static void A24(AX x)
        {
            List<TownThreat> before = x.comp.lw_townThreats?.ToList();
            try
            {
                x.comp.lw_townThreats?.RemoveAll(r => r.townId == x.t.ID);
                AThreatCall(x);
            }
            finally
            {
                x.comp.lw_townThreats = before;
            }
        }

        private static void AThreatCall(AX x)
        {
            Pawn g = AFighter(x, 8);
            ARoot(x, g, x.t);
            AGoodwill(x, 20, false);
            Abroad.TestAlwaysInTime = true;
            List<ChoiceLetter_CallHome> Letters() => ANewLetters(x).OfType<ChoiceLetter_CallHome>().ToList();
            // The fight has begun: nobody asks. Too far: counted, no letter.
            TownThreat begun = AThreat(x, true);
            Abroad.Notify_Threat(begun, x.tl);
            AExpect("a24", Letters().Count == 0, "a colonist asked to go to a fight that had begun");
            x.comp.lw_townThreats.Remove(begun);
            TownThreat threat = AThreat(x);
            int far = Abroad.StatCallsTooFarMarch;
            CaravanEta.TestUnreachable = true;
            Abroad.Notify_Threat(threat, x.tl);
            CaravanEta.TestUnreachable = false;
            AExpect("a24", Letters().Count == 0 && Abroad.StatCallsTooFarMarch == far + 1, $"an unreachable town: letters {Letters().Count}, too far {Abroad.StatCallsTooFarMarch - far}");
            // One letter, naming the animals, with no draw from the game's random numbers.
            ulong rand = ARand();
            Abroad.Notify_Threat(threat, x.tl);
            AExpect("a24", ARand() == rand, "the call drew a random number");
            ChoiceLetter_CallHome letter = Letters().FirstOrDefault();
            if (letter == null) throw new System.Exception("no call letter");
            string attackers = ThreatNews.Attackers(threat).CapitalizeFirst();
            AExpect("a24", Letters().Count == 1 && letter.pawn == g && letter.lw_threatId == threat.id && letter.bandId < 0, $"letters {Letters().Count}, for {letter.pawn?.LabelShort}, threat {letter.lw_threatId} (expected {threat.id}), band {letter.bandId}");
            AExpect("a24", letter.Text.Resolve().Contains(attackers) && letter.Text.Resolve().Contains(x.t.Label), $"the letter does not name '{attackers}' at {x.t.Label}: '{letter.Text.Resolve()}'");
            AExpect("a24", !Abroad.Moot(letter) && Abroad.CannotGo(letter) == null, $"Go disabled: {Abroad.CannotGo(letter)}");
            // They go, and count from the hour they stand in the town.
            (float attack, float defence) = TownThreats.SidesAt(threat, x.tl, threat.startTick);
            Abroad.Go(letter);
            WorldParty trip = AOf(g);
            if (trip == null) throw new System.Exception("Go sent nobody");
            AExpect("a24", letter.answered && trip.mission == (byte)EnvoyMission.PlayerHomeguard && trip.lw_threatId == threat.id && AHolders(g) == 1, $"answered {letter.answered}, mission {trip.mission}, threat {trip.lw_threatId}, holders {AHolders(g)}");
            AExpect("a24", Mathf.Abs(TownThreats.SidesAt(threat, x.tl, threat.startTick).defence - defence) < 1e-4f, "a guard on the road counts");
            AStep(trip);
            (float attackWith, float defenceWith) = TownThreats.SidesAt(threat, x.tl, threat.startTick);
            AExpect("a24", trip.phase == PartyPhase.Outbound && trip.lw_abroadSince >= 0, $"at the town: {trip.phase}, since {trip.lw_abroadSince}");
            AExpect("a24", attackWith == attack && Mathf.Abs(defenceWith / defence - 1.1f) < 1e-4f, $"a guard of level 8 there: attack {attack} -> {attackWith}, defence {defence} -> {defenceWith}");
            // They stay through the fight, are told of this one only, and walk home with the outcome.
            threat.phase = TownThreatPhase.Fight;
            threat.fightTick = trip.lw_abroadSince + 1;
            AStep(trip);
            AExpect("a24", trip.phase == PartyPhase.Outbound, "the guard left before the fight was over");
            Abroad.Notify_ThreatEnded(new TownThreat { id = threat.id + 100000, townId = x.t.ID }, true, attackers);
            AExpect("a24", trip.lw_abroadBattle == AbroadBattle.None, "the end of another attack was theirs");
            int chronicled = HChronicle(x.comp, "LW_ColonyDefended"), goodwill = x.f.PlayerGoodwill;
            Abroad.Notify_ThreatEnded(threat, true, attackers);
            AExpect("a24", trip.lw_abroadBattle == AbroadBattle.Held && trip.lw_battleThreat == attackers, $"told: {trip.lw_abroadBattle}, '{trip.lw_battleThreat}'");
            x.comp.lw_townThreats.Remove(threat);
            Mercenaries.TestOutcome = 0;
            AStep(trip);
            AExpect("a24", trip.phase == PartyPhase.Returning && ANewLetters(x).Last().Label.Resolve() == AText("LW_CallHome_HeldLabel", x.t.Label.Named("0")), $"held: {trip.phase}, letter '{ANewLetters(x).LastOrDefault()?.Label}'");
            AExpect("a24", ANewLetters(x).Last() is ChoiceLetter held && held.Text.Resolve().Contains(attackers), "the letter does not say against what");
            AExpect("a24", HChronicle(x.comp, "LW_ColonyDefended") == chronicled + 1 && x.f.PlayerGoodwill > goodwill, $"chronicle {chronicled} -> {HChronicle(x.comp, "LW_ColonyDefended")}, goodwill {goodwill} -> {x.f.PlayerGoodwill}");
            AHome(x, trip);
            // A lost fight: the town still stands, and the letter says so instead of a fall.
            WorldParty Guard(TownThreat r)
            {
                Pawn p = AFighter(x, 6);
                ARoot(x, p, x.t);
                WorldParty w = Abroad.Send(p, x.t, EnvoyMission.PlayerHomeguard, null, r.id);
                if (w == null) throw new System.Exception("Send returned null");
                return w;
            }
            TownThreat lost = AThreat(x);
            WorldParty second = Guard(lost);
            AStep(second);
            Abroad.Notify_ThreatEnded(lost, false, attackers);
            x.comp.lw_townThreats.Remove(lost);
            AExpect("a24", second.lw_abroadBattle == AbroadBattle.Fell, $"a lost fight: {second.lw_abroadBattle}");
            AStep(second);
            AExpect("a24", second.phase == PartyPhase.Returning && ANewLetters(x).Last().Label.Resolve() == AText("LW_CallHome_ThreatLostLabel", x.t.Label.Named("0")), $"lost: {second.phase}, letter '{ANewLetters(x).LastOrDefault()?.Label}'");
            AHome(x, second);
            // Too late, and in vain: they say so and turn back, without an outcome.
            TownThreat late = AThreat(x);
            WorldParty third = Guard(late), fourth = Guard(late);
            late.phase = TownThreatPhase.Fight;
            late.fightTick = Find.TickManager.TicksGame - 1;
            int letters = ANewLetters(x).Count;
            Pawn tooLate = third.Passengers.First(), vain = fourth.Passengers.First();
            AStep(third);
            if (third.phase == PartyPhase.Outbound) AStep(third);
            AExpect("a24", third.phase == PartyPhase.Returning && ASaid(AMsg("LW_CallHome_ThreatBegun", tooLate.Named("PAWN"), x.t.Label.Named("TOWN"))), $"after the fight began: {third.phase}");
            ChoiceLetter_CallHome moot = ALetter(x, AFighter(x, 5), null);
            moot.lw_threatId = late.id;
            x.comp.lw_townThreats.Remove(late);
            AStep(fourth);
            if (fourth.phase == PartyPhase.Outbound) AStep(fourth);
            AExpect("a24", fourth.phase == PartyPhase.Returning && ASaid(AMsg("LW_CallHome_ThreatGone", vain.Named("PAWN"), x.t.Label.Named("TOWN"))), $"after the attack was over: {fourth.phase}");
            AExpect("a24", Abroad.Moot(moot) && Abroad.CannotGo(moot) == AText("LW_CallHome_Safe", x.t.Label.Named("0")), $"a call whose attack is over: '{Abroad.CannotGo(moot)}'");
            AExpect("a24", ANewLetters(x).Count == letters + 1, $"letters {letters} -> {ANewLetters(x).Count} (only the one set up here)");
            AHome(x, third);
            AHome(x, fourth);
        }

        /// <summary>A hired fighter whose employer's town changed hands, or is gone, turns back and the colony hears why.</summary>
        private static void A23(AX x)
        {
            foreach (bool gone in new[] { false, true })
            {
                string how = gone ? "town gone" : "town captured";
                Pawn fighter = AFighter(x, 6);
                WorldParty merc = Mercenaries.Hire(fighter, x.f, x.t, 100);
                if (merc == null) throw new System.Exception("Hire returned null");
                int fights = Mercenaries.StatFights;
                string told;
                if (gone)
                {
                    merc.destinationId = 987654;
                    told = AMsg("LW_Merc_TownLost", fighter.Named("PAWN"));
                    merc.kind.Worker.DestinationLost(merc);
                }
                else
                {
                    told = AMsg("LW_Merc_TurnedBack", fighter.Named("PAWN"), x.t.Label.Named("TOWN"));
                    x.t.SetFaction(x.e);
                    try
                    {
                        PlayerDiplomacy.Answer(merc);
                    }
                    finally
                    {
                        x.t.SetFaction(x.f);
                    }
                }
                // A long text comes in lines: the first one is enough.
                AExpect("a23", ASaid(MessageLines.Split(told)[0]), $"{how}: the colony was not told why {fighter.LabelShort} turned back");
                AExpect("a23", merc.phase == PartyPhase.Returning && Mercenaries.StatFights == fights && merc.silver == 0f, $"{how}: {merc.phase}, fights +{Mercenaries.StatFights - fights}, silver {merc.silver}");
                AHome(x, merc);
                AExpect("a23", fighter.Spawned && !fighter.Dead && AHolders(fighter) == 1, $"{how}: the fighter is not home (spawned {fighter.Spawned}, dead {fighter.Dead}, holders {AHolders(fighter)})");
            }
        }

        // ---- across the save ----

        private static int aTripPawn = -1, aGuestPawn = -1, aBandId = -1, aLetterId = -1, aUntil, aSince, aTaught, aFactionId = -1, aTownId = -1;
        private static string aSkill;
        private static (int baseGoodwill, FactionRelationKind kind)[] aRelations;
        private static int aOldTaught, aEnemyId = -1;

        /// <summary>Before the halfway save a trip, a called band and a call letter are made and left for the save; nothing here may stop
        /// the save (a failure is a problem, never a throw).</summary>
        private static void AbroadBeforeSave()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Map map = Neighbourhood.Home;
            AX x = null;
            try
            {
                x = map == null ? null : AFixture(comp, map);
            }
            catch (System.Exception e)
            {
                problems.Add($"a12: the fixture threw {e.GetType().Name}: {e.Message}");
                Log.Message($"{AT}a12: the fixture threw {e}");
                return;
            }
            if (x == null)
            {
                problems.Add("a12: no fixture to save a trip for");
                return;
            }
            // What the reload must put back is known as soon as the fixture has changed it.
            aFactionId = x.f.loadID;
            aTownId = x.t.ID;
            aRelations = x.relations;
            aEnemyId = x.e.loadID;
            aOldTaught = x.fs.lw_lastTaughtTick;
            try
            {
                Abroad.TestColonyTech = TechLevel.Animal;
                SkillDef skill = AExpectedSkill(x.tl);
                Pawn p = AGen(x, q => q.skills.GetSkill(skill).Level = 4, false, skill);
                WorldParty trip = Abroad.Send(p, x.t, EnvoyMission.PlayerLearn);
                if (trip == null)
                {
                    problems.Add("a12: Send returned null");
                    return;
                }
                AStep(trip);
                trip.lw_abroadBattle = AbroadBattle.Held;
                trip.lw_calledHome = true;
                aTripPawn = p.thingIDNumber;
                aSkill = trip.lw_abroadSkill?.defName;
                aUntil = trip.lw_abroadUntil;
                aSince = trip.lw_abroadSince;
                // The pieces the saved party must keep: its pawn must stay out of the clean-up below (the world keeps it).
                x.pawns.Remove(p);
                WorldParty band = ABand(x, x.eTown, x.t);
                band.lw_calledHome = true;
                aBandId = band.ID;
                x.bands.Clear();
                Pawn guest = AFighter(x, 5);
                ChoiceLetter_CallHome letter = ALetter(x, guest, band);
                aLetterId = letter.bandId;
                aGuestPawn = guest.thingIDNumber;
                x.pawns.Remove(guest);
                x.fs.lw_lastTaughtTick = 123456;
                aTaught = 123456;
                x.letters.Add(letter);
                x.archive.Add(letter);
                x.partiesBefore.Add(trip);
                x.partiesBefore.Add(band);
            }
            catch (System.Exception e)
            {
                problems.Add($"a12: before the save {e.GetType().Name}: {e.Message}");
                Log.Message($"{AT}a12: before the save {e}");
            }
            finally
            {
                ASafe("a12", () =>
                {
                    Abroad.TestColonyTech = x.colonyTech;
                    Abroad.TestAlwaysInTime = x.alwaysInTime;
                });
                ASafe("a12", () => AClean(x));
            }
        }

        private static void AbroadAfterReload()
        {
            if (aFactionId < 0) return;
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Faction f = comp.FactionById(aFactionId);
            Faction enemy = comp.FactionById(aEnemyId);
            FactionState fs = f == null ? null : comp.StateFor(f);
            // The test's own pieces, by what the save kept of them (nothing else of the world's is touched).
            WorldParty trip = aTripPawn < 0 ? null : WorldParty.All.FirstOrDefault(w => Abroad.Is(w) && w.Passengers.Any(p => p.thingIDNumber == aTripPawn));
            WorldParty band = aBandId < 0 ? null : WorldParty.All.FirstOrDefault(w => w.ID == aBandId);
            ChoiceLetter_CallHome letter = aGuestPawn < 0 ? null
                : Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_CallHome>().FirstOrDefault(l => l.bandId == aLetterId && l.pawn != null && l.pawn.thingIDNumber == aGuestPawn);
            try
            {
                // No trip: the problem was recorded before the save, so the case is not counted.
                if (aTripPawn >= 0)
                {
                    AExpect("a12", trip != null, "the staying party did not survive the save");
                    if (trip != null)
                    {
                        Pawn p = trip.Passengers.First(q => q.thingIDNumber == aTripPawn);
                        AExpect("a12", trip.lw_abroadSince == aSince && trip.lw_abroadUntil == aUntil, $"since {trip.lw_abroadSince}/{aSince}, until {trip.lw_abroadUntil}/{aUntil}");
                        AExpect("a12", trip.lw_abroadSkill != null && trip.lw_abroadSkill.defName == aSkill && trip.lw_abroadBattle == AbroadBattle.Held && trip.lw_calledHome,
                            $"skill {trip.lw_abroadSkill?.defName}/{aSkill}, battle {trip.lw_abroadBattle}, called {trip.lw_calledHome}");
                        AExpect("a12", AHolders(p) == 1, $"holders {AHolders(p)}");
                        bool stays = !AStep(trip);
                        AExpect("a12", stays && !trip.Destroyed && trip.phase == PartyPhase.Outbound, $"after the load the step: stays {stays}, destroyed {trip.Destroyed}, phase {trip.phase}");
                    }
                    AExpect("a12", band != null && band.lw_calledHome, $"the called band: {(band == null ? "gone" : "flag " + band.lw_calledHome)}");
                    AExpect("a12", letter != null && letter.townId == aTownId && !letter.answered && letter.ownerId == aFactionId && !letter.townName.NullOrEmpty(), $"the call letter: {(letter == null ? "missing" : "town " + letter.townId + ", owner " + letter.ownerId + ", answered " + letter.answered)}");
                    AExpect("a12", fs != null && fs.lw_lastTaughtTick == aTaught, $"lw_lastTaughtTick {fs?.lw_lastTaughtTick}/{aTaught}");
                    aCases++;
                }
            }
            catch (System.Exception e)
            {
                problems.Add($"a12: after the reload {e.GetType().Name}: {e.Message}");
                Log.Message($"{AT}a12: after the reload {e}");
            }
            finally
            {
                // However the checks ended, and whether or not a trip was made: the test's pieces go and the fixture's changes are put
                // back.
                ASafe("a12", () =>
                {
                    if (trip != null && !trip.Destroyed)
                    {
                        Pawn p = trip.Passengers.FirstOrDefault(q => q.thingIDNumber == aTripPawn);
                        trip.Tile = Neighbourhood.Home.Tile;
                        trip.Disband();
                        HDropPawn(p);
                    }
                });
                ASafe("a12", () => band?.Disband());
                ASafe("a12", () =>
                {
                    if (letter == null) return;
                    letter.answered = true;
                    if (Find.LetterStack.LettersListForReading.Contains(letter)) Find.LetterStack.RemoveLetter(letter);
                    comp.roots.RemoveAll(r => r.pawn == letter.pawn);
                    HDropPawn(letter.pawn);
                });
                ASafe("a12", () =>
                {
                    if (fs != null) fs.lw_lastTaughtTick = aOldTaught;
                });
                ASafe("a12", () =>
                {
                    if (f != null && enemy != null && aRelations != null) ARestoreRelations(f, enemy, aRelations);
                    if (f != null)
                        foreach (Map m in Find.Maps) m.attackTargetsCache.Notify_FactionHostilityChanged(Faction.OfPlayer, f);
                });
                aTripPawn = -1;
                aFactionId = -1;
            }
            Log.Message($"{AT}cases={aCases}/24");
            if (aRan && aCases != 24) problems.Add($"abroad cases={aCases}/24");
        }
    }
}
