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
    /// <summary>Bounties on named people (specs/bounties.md): b1-b20 after the abroad cases, b21 across the halfway save; every case
    /// starts and ends with what it made removed and given back.</summary>
    public static partial class PrisonerChecks
    {
        private const string BT = "[LivingWorld:test] bounties ";
        private static int bCases;
        private static bool bRan;

        /// <summary>A named precondition the world cannot give: the case counts as reached.</summary>
        private sealed class BSkip : System.Exception
        {
            public BSkip(string why) : base(why) { }
        }

        private sealed class BX
        {
            public LivingWorldComponent comp;
            public Map map;
            public Faction f, p;
            public FactionState fs, ps;
            public Settlement t, u;
            public CompSettlementLife tl, ul;
            public War war;
            public bool madeWar;
            public readonly List<Pawn> pawns = new List<Pawn>();
            public readonly List<WorldParty> bands = new List<WorldParty>();
            public readonly List<Caravan> caravans = new List<Caravan>();
            public readonly List<Lord> lords = new List<Lord>();
            public readonly List<Bounty> kept = new List<Bounty>();
            public HashSet<Letter> letters;
            public HashSet<IArchivable> archive;
            public HashSet<WorldParty> partiesBefore;
        public List<(WorldParty party, int figureId)> ridersBefore;
            public HashSet<Thing> pods, silver;
            public List<Figure> figuresBefore;
            public Dictionary<Figure, Dictionary<System.Reflection.FieldInfo, object>> figureFields = new Dictionary<Figure, Dictionary<System.Reflection.FieldInfo, object>>();
            public List<IncidentContext> contextsBefore;
            public ChronicleLog.State chronicle;
            public readonly List<(object target, Dictionary<System.Reflection.FieldInfo, object> fields)> objects = new List<(object, Dictionary<System.Reflection.FieldInfo, object>)>();
            public List<(Grievance g, float amount)> fGrievances, pGrievances;
            public (int baseGoodwill, FactionRelationKind kind)[] relations;
            public Pawn fLeader, pLeader;
            public Dictionary<int, int> feudEnded;
            public List<KeyValuePair<Pawn, Pawn>> hunters;
            public List<TributaryRecord> tributaries;
            public List<Deed> deeds;
            public int lastBounty;
            public SimClock.State clock;
            public bool warEnded;
            public int warEndTicks;
            public bool bounties, figures, hostages, prepared, noMap, retireNow, offerNow, postNow, noHome;
            public List<PrisonerRecord> recordsBefore;
            public List<PendingRevenge> revengeBefore;
            public List<QueuedIncident> queuedBefore;
        }

        private static void BExpect(string id, bool ok, string msg)
        {
            if (!ok) problems.Add($"{id}: {msg}");
        }

        private static int BNow => Find.TickManager.TicksGame;

        private static readonly System.Reflection.FieldInfo BMessages = AccessTools.Field(typeof(Messages), "liveMessages");

        private static List<Message> BLive() => (List<Message>)BMessages.GetValue(null);

        /// <summary>How many live messages say this (the game capitalises the first letter, and takes a repeat of the same text
        /// away).</summary>
        private static int BMsg(string text) => BLive().Count(m => m.text == text.CapitalizeFirst());

        private static string BEndText(BX x, Bounty b, string end) =>
            ("LW_BountyEnd_" + end).Translate(b.name.Named("NAME"), b.posterName.Named("POSTER"), x.f.Name.Named("FACTION")).Resolve();

        private static int BChron(LivingWorldComponent comp, string defName) => comp.chronicle.entries.Count(e => e.defName == defName);

        private static int BPods(BX x) => x.map.listerThings.ThingsOfDef(ThingDefOf.DropPodIncoming).Count;

        private static List<ChoiceLetter_BountyHandOver> BHandLetters() => Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_BountyHandOver>().ToList();

        // ---- The fixture ----

        private static BX BFixture(LivingWorldComponent comp, Map map)
        {
            List<Faction> sim = Find.FactionManager.AllFactionsListForReading.Where(a => FactionState.IsSimulated(a) && !a.defeated && !a.def.permanentEnemy && comp.StateFor(a) != null).ToList();
            CompSettlementLife Town(Faction fac, System.Func<CompSettlementLife, bool> also = null) =>
                comp.StateFor(fac).settlements.Where(s => s.Active && s.Settlement.Faction == fac && s.Settlement.Tile.Layer == map.Tile.Layer && Find.WorldReachability.CanReach(s.Settlement.Tile, map.Tile) && (also == null || also(s)))
                    .OrderBy(s => Find.WorldGrid.ApproxDistanceInTiles(s.Settlement.Tile, map.Tile)).FirstOrDefault();
            foreach (Faction f in sim)
            {
                CompSettlementLife tl = Town(f, s => Figures.FindFor(s.Settlement.ID, FigureRole.Warlord) == null && !comp.figures.Any(g => g.homeId == s.Settlement.ID && g.role == FigureRole.Warlord));
                if (tl == null) continue;
                foreach (Faction p in sim)
                {
                    if (p == f || !p.HasGoodwill || !Diplomacy.Diplomatic(p) || Tributaries.IsClient(p)) continue;
                    CompSettlementLife ul = Town(p);
                    if (ul == null) continue;
                    var x = new BX { comp = comp, map = map, f = f, p = p, fs = comp.StateFor(f), ps = comp.StateFor(p), tl = tl, ul = ul, t = tl.Settlement, u = ul.Settlement };
                    BTake(x);
                    LivingWorldMod.Stored.bounties = true;
                    LivingWorldMod.Stored.figures = true;
                    LivingWorldTuningDef t = Tuning.T;
                    t.bountyChancePerDay = 0f;
                    t.bountyRange = 1000f;
                    x.ps.treasury = 20000f;
                    BWar(x);
                    BStance(x.f, -100, true);
                    BStance(x.p, 50, false);
                    return x;
                }
            }
            return null;
        }

        /// <summary>What the cases may change, as it is now.</summary>
        private static void BTake(BX x)
        {
            LivingWorldComponent comp = x.comp;
            x.letters = new HashSet<Letter>(Find.LetterStack.LettersListForReading);
            x.archive = new HashSet<IArchivable>(Find.Archive.ArchivablesListForReading);
            x.partiesBefore = new HashSet<WorldParty>(WorldParty.All);
            x.ridersBefore = WorldParty.All.Select(w => (w, w.lw_figureId)).ToList();
            x.pods = new HashSet<Thing>(x.map.listerThings.ThingsOfDef(ThingDefOf.DropPodIncoming));
            x.silver = new HashSet<Thing>(x.map.listerThings.ThingsOfDef(ThingDefOf.Silver));
            x.figuresBefore = comp.figures.ToList();
            x.figureFields.Clear();
            foreach (Figure fig in x.figuresBefore) x.figureFields[fig] = HValueFields(fig);
            x.contextsBefore = comp.contexts.ToList();
            x.chronicle = comp.chronicle.Snapshot();
            x.objects.Clear();
            foreach (object o in new object[] { Tuning.T, x.tl, x.ul }.Concat(comp.factionStates)) x.objects.Add((o, HValueFields(o)));
            x.fGrievances = x.fs.grievances.Select(g => (g, g.amount)).ToList();
            x.pGrievances = x.ps.grievances.Select(g => (g, g.amount)).ToList();
            x.relations = BRelations(x).Select(r => (r.baseGoodwill, r.kind)).ToArray();
            x.fLeader = x.f.leader;
            x.pLeader = x.p.leader;
            x.feudEnded = new Dictionary<int, int>(comp.feudEnded);
            x.hunters = Feuds.Hunters.ToList();
            x.tributaries = comp.tributaries.ToList();
            x.deeds = comp.deeds.ToList();
            x.lastBounty = comp.lastBountyTick;
            x.clock = SimClock.Save();
            x.bounties = LivingWorldMod.Stored.bounties;
            x.figures = LivingWorldMod.Stored.figures;
            x.hostages = LivingWorldMod.Stored.hostages;
            x.prepared = comp.preparedForRemoval;
            x.noMap = Interception.TestNoMap;
            x.retireNow = Careers.TestRetireNow;
            x.offerNow = Prisoners.TestOfferNow;
            x.postNow = Bounties.TestPostNow;
            x.noHome = Bounties.TestNoHome;
            x.recordsBefore = comp.prisoners.ToList();
            comp.prisoners.Clear();
            x.revengeBefore = comp.revenge.ToList();
            comp.revenge.Clear();
            x.queuedBefore = HQueue().Where(HTagged).ToList();
            HQueue().RemoveAll(HTagged);
        }

        private static IEnumerable<FactionRelation> BRelations(BX x) =>
            new[] { x.f.RelationWith(Faction.OfPlayer), Faction.OfPlayer.RelationWith(x.f), x.p.RelationWith(Faction.OfPlayer), Faction.OfPlayer.RelationWith(x.p), x.p.RelationWith(x.f), x.f.RelationWith(x.p) };

        /// <summary>The faction's stance towards the colony set directly (the maps' attack target caches are told, as <see cref="HStance"/>
        /// does).</summary>
        private static void BStance(Faction fac, int goodwill, bool hostile)
        {
            bool was = fac.HostileTo(Faction.OfPlayer);
            foreach (FactionRelation rel in new[] { fac.RelationWith(Faction.OfPlayer), Faction.OfPlayer.RelationWith(fac) })
            {
                rel.baseGoodwill = goodwill;
                rel.kind = hostile ? FactionRelationKind.Hostile : FactionRelationKind.Neutral;
            }
            if (was == hostile) return;
            foreach (Map m in Find.Maps) m.attackTargetsCache.Notify_FactionHostilityChanged(Faction.OfPlayer, fac);
        }

        /// <summary>A war of P and F is on (the world's own, or one made here), and the two are hostile to each other.</summary>
        private static void BWar(BX x)
        {
            x.war = Diplomacy.ActiveWar(x.comp, x.p, x.f);
            if (x.war == null)
            {
                x.war = new War { id = x.comp.NextId(), factionA = x.p.loadID, factionB = x.f.loadID, nameA = x.p.Name, nameB = x.f.Name, startTicks = BNow };
                x.comp.wars.Add(x.war);
                x.madeWar = true;
            }
            x.warEnded = x.war.ended;
            x.warEndTicks = x.war.endTicks;
            foreach (FactionRelation rel in new[] { x.p.RelationWith(x.f), x.f.RelationWith(x.p) }) rel.kind = FactionRelationKind.Hostile;
        }

        // ---- Clean-up ----

        private static void BSafe(string id, System.Action step)
        {
            try
            {
                step();
            }
            catch (System.Exception e)
            {
                problems.Add($"{id}: clean-up threw {e.GetType().Name}: {e.Message}");
                Log.Message($"{BT}{id}: clean-up threw {e}");
            }
        }

        /// <summary>Everything a case made is gone and everything it changed is as it was (the bounties of <see cref="BX.kept"/>
        /// stay).</summary>
        private static void BClean(BX x, string id)
        {
            LivingWorldComponent comp = x.comp;
            BSafe(id, () => Messages.Clear());
            BSafe(id, () =>
            {
                foreach (Letter l in Find.LetterStack.LettersListForReading.Where(l => !x.letters.Contains(l)).ToList())
                {
                    if (l is ChoiceLetter_CallHome c) c.answered = true;
                    Find.LetterStack.RemoveLetter(l);
                }
                foreach (IArchivable a in Find.Archive.ArchivablesListForReading.Where(a => !x.archive.Contains(a)).ToList()) Find.Archive.Remove(a);
            });
            BSafe(id, () =>
            {
                comp.bounties.RemoveAll(b => !x.kept.Contains(b));
                comp.lastBountyTick = x.lastBounty;
            });
            BSafe(id, () =>
            {
                foreach (WorldParty w in WorldParty.All.Where(w => !x.partiesBefore.Contains(w) && !w.Destroyed).ToList()) w.Disband();
                x.bands.Clear();
                // The world's own bands ride as they did.
                foreach ((WorldParty party, int figureId) r in x.ridersBefore)
                    if (!r.party.Destroyed) r.party.lw_figureId = r.figureId;
            });
            BSafe(id, () =>
            {
                foreach (Lord lord in x.lords) lord.lordManager?.RemoveLord(lord);
                x.lords.Clear();
                comp.contexts.Clear();
                comp.contexts.AddRange(x.contextsBefore);
            });
            BSafe(id, () =>
            {
                foreach (Caravan c in x.caravans) RoadChecks.DisposeCaravan(c);
                x.caravans.Clear();
            });
            BSafe(id, () =>
            {
                comp.prisoners.Clear();
                foreach (Pawn p in x.pawns) HDropPawn(p);
                x.pawns.Clear();
            });
            BSafe(id, () =>
            {
                comp.figures.Clear();
                comp.figures.AddRange(x.figuresBefore);
                foreach (KeyValuePair<Figure, Dictionary<System.Reflection.FieldInfo, object>> kv in x.figureFields)
                    foreach (KeyValuePair<System.Reflection.FieldInfo, object> fv in kv.Value)
                        fv.Key.SetValue(kv.Key, fv.Value is List<int> l ? new List<int>(l) : fv.Value);
                Figures.ResetCache();
            });
            BSafe(id, () => HPurgeAllRevenge(comp));
            BSafe(id, () =>
            {
                FactionRelation[] relations = BRelations(x).ToArray();
                for (int i = 0; i < relations.Length; i++)
                {
                    relations[i].baseGoodwill = x.relations[i].baseGoodwill;
                    relations[i].kind = x.relations[i].kind;
                }
                foreach (Map m in Find.Maps)
                {
                    m.attackTargetsCache.Notify_FactionHostilityChanged(Faction.OfPlayer, x.f);
                    m.attackTargetsCache.Notify_FactionHostilityChanged(Faction.OfPlayer, x.p);
                }
            });
            BSafe(id, () =>
            {
                foreach ((object target, Dictionary<System.Reflection.FieldInfo, object> fields) o in x.objects)
                    foreach (KeyValuePair<System.Reflection.FieldInfo, object> kv in o.fields) kv.Key.SetValue(o.target, kv.Value is List<int> l ? new List<int>(l) : kv.Value);
                x.fs.grievances.RemoveAll(g => !x.fGrievances.Any(o => o.g == g));
                x.ps.grievances.RemoveAll(g => !x.pGrievances.Any(o => o.g == g));
                foreach ((Grievance g, float amount) g in x.fGrievances.Concat(x.pGrievances)) g.g.amount = g.amount;
                x.f.leader = x.fLeader;
                x.p.leader = x.pLeader;
            });
            BSafe(id, () =>
            {
                comp.feudEnded.Clear();
                foreach (KeyValuePair<int, int> kv in x.feudEnded) comp.feudEnded[kv.Key] = kv.Value;
                Feuds.Hunters.Clear();
                foreach (KeyValuePair<Pawn, Pawn> kv in x.hunters) Feuds.Hunters[kv.Key] = kv.Value;
                comp.tributaries.Clear();
                comp.tributaries.AddRange(x.tributaries);
                comp.deeds.Clear();
                comp.deeds.AddRange(x.deeds);
                if (x.madeWar) comp.wars.Remove(x.war);
                x.war.ended = x.warEnded;
                x.war.endTicks = x.warEndTicks;
            });
            BSafe(id, () =>
            {
                comp.chronicle.Restore(x.chronicle);
                foreach (Thing pod in x.map.listerThings.ThingsOfDef(ThingDefOf.DropPodIncoming).Where(t => !x.pods.Contains(t)).ToList()) pod.Destroy();
                foreach (Thing coins in x.map.listerThings.ThingsOfDef(ThingDefOf.Silver).Where(t => !x.silver.Contains(t)).ToList()) coins.Destroy();
            });
            BSafe(id, () =>
            {
                LivingWorldMod.Stored.bounties = x.bounties;
                LivingWorldMod.Stored.figures = x.figures;
                LivingWorldMod.Stored.hostages = x.hostages;
                comp.preparedForRemoval = x.prepared;
                SimClock.Restore(x.clock);
                Interception.TestNoMap = x.noMap;
                Careers.TestRetireNow = x.retireNow;
                Prisoners.TestOfferNow = x.offerNow;
                Bounties.TestPostNow = x.postNow;
                Bounties.TestNoHome = x.noHome;
                Bounties.LastPayment = null;
                Interception.LastContext = null;
                Bridge.PreferredSource.Remove(x.f.loadID);
            });
            BSafe(id, () => Messages.Clear());
        }

        /// <summary>The fixture's last step: the world's own records and vendettas are given back.</summary>
        private static void BRestoreWorld(BX x)
        {
            x.comp.prisoners.Clear();
            x.comp.prisoners.AddRange(x.recordsBefore);
            x.comp.revenge.Clear();
            x.comp.revenge.AddRange(x.revengeBefore);
            HQueue().RemoveAll(HTagged);
            HQueue().AddRange(x.queuedBefore);
        }

        private static void BCase(BX x, string id, System.Action body)
        {
            BClean(x, id);
            BSetup(x);
            try
            {
                body();
                bCases++;
            }
            catch (BSkip s)
            {
                bCases++;
                Log.Message($"{BT}{id}: SKIP ({s.Message})");
            }
            catch (System.Exception e)
            {
                problems.Add($"{id}: threw {e.GetType().Name}: {e.Message}");
                Log.Message($"{BT}{id}: threw {e}");
            }
            finally
            {
                BClean(x, id);
            }
        }

        /// <summary>The fixture's own setting of the scene, again after every clean-up.</summary>
        private static void BSetup(BX x)
        {
            LivingWorldMod.Stored.bounties = true;
            LivingWorldMod.Stored.figures = true;
            LivingWorldTuningDef t = Tuning.T;
            t.bountyChancePerDay = 0f;
            t.bountyRange = 1000f;
            x.ps.treasury = 20000f;
            BWar(x);
            BStance(x.f, -100, true);
            BStance(x.p, 50, false);
            Messages.Clear();
        }

        // ---- Pieces ----

        private static Pawn BFresh(BX x, Faction fac)
        {
            Pawn p = PawnGenerator.GeneratePawn(new PawnGenerationRequest(fac.RandomPawnKind(), fac, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true, canGeneratePawnRelations: false,
                fixedBiologicalAge: 40f, fixedChronologicalAge: 40f));
            x.pawns.Add(p);
            return p;
        }

        /// <summary>A warlord as the world keeps one: a world pawn of the faction with a figure of the town (<paramref name="of"/>: the
        /// figure's faction, when not the town's).</summary>
        private static Figure BW(BX x, Settlement town, bool renowned = false, Faction of = null)
        {
            of ??= town.Faction;
            Pawn p = BFresh(x, of);
            Find.WorldPawns.PassToWorld(p, PawnDiscardDecideMode.KeepForever);
            var fig = new Figure
            {
                id = x.comp.NextId(), pawn = p, role = FigureRole.Warlord, status = FigureStatus.Active, factionId = of.loadID, homeId = town.ID, homeName = town.Label, name = p.Name.ToStringFull,
                sinceTicks = SimClock.Now, visits = renowned ? Careers.DreadRaids : 0,
            };
            x.comp.figures.Add(fig);
            Figures.ResetCache();
            return fig;
        }

        private static WorldParty BBand(BX x, Settlement from, Settlement to, bool rider, float? strength = null)
        {
            CompSettlementLife source = from.GetComponent<CompSettlementLife>(), target = to.GetComponent<CompSettlementLife>();
            // A warlord rides only a band at the points bar.
            float sent = strength ?? (rider ? Mathf.Max(100f, Tuning.T.warlordMinPoints) : 100f);
            source.garrison += sent;
            BandLaunch launch = Military.LaunchBand(x.comp, x.comp.StateFor(from.Faction), source, target, sent, withRider: rider);
            if (launch.party == null) throw new BSkip("no room for a party on the world map");
            x.bands.Add(launch.party);
            return launch.party;
        }

        private static IntVec3 BEdge(BX x) => CellFinder.TryFindRandomEdgeCellWith(c => c.Standable(x.map) && !c.Fogged(x.map), x.map, CellFinder.EdgeRoadChance_Ignore, out IntVec3 cell) ? cell : x.map.Center;

        /// <summary>A world pawn put on the colony's map (at its edge).</summary>
        private static Pawn BSpawn(BX x, Pawn p)
        {
            if (Find.WorldPawns.Contains(p)) Find.WorldPawns.RemovePawn(p);
            GenSpawn.Spawn(p, BEdge(x), x.map);
            return p;
        }

        private static Pawn BColonist(BX x)
        {
            Pawn p = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true, canGeneratePawnRelations: false));
            if (!CellFinder.TryFindRandomCellNear(x.map.Center, x.map, 12, c => c.Standable(x.map), out IntVec3 cell)) cell = x.map.Center;
            GenSpawn.Spawn(p, cell, x.map);
            x.pawns.Add(p);
            return p;
        }

        private static void BCapture(BX x, Pawn p)
        {
            if (Find.WorldPawns.Contains(p)) Find.WorldPawns.RemovePawn(p);
            if (!p.Spawned)
            {
                if (!CellFinder.TryFindRandomCellNear(x.map.Center, x.map, 10, c => c.Standable(x.map), out IntVec3 cell)) cell = x.map.Center;
                GenSpawn.Spawn(p, cell, x.map);
            }
            p.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Prisoner);
        }

        /// <summary>A caravan of the colony at T's tile, with a colonist (and the pawns asked for) in it; disposed of by the
        /// clean-up.</summary>
        private static Caravan BCaravan(BX x, params Pawn[] with)
        {
            Pawn colonist = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true, canGeneratePawnRelations: false));
            Caravan c = RoadChecks.MakeCaravan(x.t.Tile, new[] { colonist }.Concat(with).ToArray());
            x.caravans.Add(c);
            return c;
        }

        private static Bounty BPost(BX x, Figure w, int reward = 1000) => Bounties.Post(w, x.p, reward);

        /// <summary>A bounty on a fresh warlord of T, held: the warlord is captured at home; returns the bounty and the
        /// letter.</summary>
        private static (Figure w, Bounty b, ChoiceLetter_BountyHandOver letter) BHeld(BX x, bool renowned = false)
        {
            Figure w = BW(x, x.t, renowned);
            Bounty b = BPost(x, w);
            BCapture(x, w.pawn);
            ChoiceLetter_BountyHandOver letter = BHandLetters().FirstOrDefault(l => l.bountyId == b.id);
            if (b.phase != BountyPhase.Held || letter == null) throw new System.Exception($"precondition: the captured target's bounty is {b.phase}, letter {(letter == null ? "missing" : "there")}");
            return (w, b, letter);
        }

        private static void BKill(Pawn victim, Pawn instigator) => victim.Kill(instigator == null ? (DamageInfo?)null : new DamageInfo(DamageDefOf.Cut, 500f, instigator: instigator));

        private static float BTreasury(Faction fac) => LivingWorldComponent.Instance.StateFor(fac).treasury;

        private static string BOnly(IEnumerable<string> items) => string.Join(",", items);

        // ---- The cases ----

        private static void BountyChecks(LivingWorldComponent comp, Map map)
        {
            BX x = BFixture(comp, map);
            if (x == null)
            {
                problems.Add("bounties: no faction with an active town without a warlord and a second one at war with it");
                return;
            }
            Log.Message($"{BT}fixture: {x.f.Name} (F, {x.t.Label}) and {x.p.Name} (P, {x.u.Label}), war made {x.madeWar}");
            bRan = true;
            int figuresBefore = comp.figures.Count;
            try
            {
                BCase(x, "b1", () => B1(x));
                BCase(x, "b2", () => B2(x));
                BCase(x, "b3", () => B3(x));
                BCase(x, "b4", () => B4(x));
                BCase(x, "b5", () => B5(x));
                BCase(x, "b6", () => B6(x));
                BCase(x, "b7", () => B7(x));
                BCase(x, "b8", () => B8(x));
                BCase(x, "b9", () => B9(x));
                BCase(x, "b10", () => B10(x));
                BCase(x, "b11", () => B11(x));
                BCase(x, "b12", () => B12(x));
                BCase(x, "b13", () => B13(x));
                BCase(x, "b14", () => B14(x));
                BCase(x, "b15", () => B15(x));
                BCase(x, "b16", () => B16(x));
                BCase(x, "b17", () => B17(x));
                BCase(x, "b18", () => B18(x));
                BCase(x, "b19", () => B19(x));
                BCase(x, "b20", () => B20(x));
                BCase(x, "b22", () => B22(x));
            }
            finally
            {
                BClean(x, "bounties");
                BSafe("bounties", () => BRestoreWorld(x));
            }
            BExpect("bounties", comp.figures.Count == figuresBefore, $"figures {figuresBefore} -> {comp.figures.Count}");
            BExpect("bounties", comp.bounties.Count == 0, $"{comp.bounties.Count} bounties left");
            BExpect("bounties", x.ridersBefore.All(r => r.party.Destroyed || r.party.lw_figureId == r.figureId), "a band of the world's carries another rider than before the cases");
            Log.Message($"{BT}the world's own riders kept through the cases: {x.ridersBefore.Count(r => !r.party.Destroyed && r.figureId >= 0)}");
            Log.Message($"{BT}cases={bCases}/22 (b21 counts after the reload)");
        }

        /// <summary>b1: a rider at launch.</summary>
        private static void B1(BX x)
        {
            Figure w = BW(x, x.t);
            int assigned = Riders.StatAssigned;
            WorldParty band = BBand(x, x.t, x.u, true);
            BExpect("b1", band.lw_figureId == w.id, $"the band's rider {band.lw_figureId}, the warlord {w.id}");
            BExpect("b1", Riders.Riding(w) && Riders.PartyOf(w) == band, "the warlord does not ride with the band");
            BExpect("b1", Riders.StatAssigned == assigned + 1, $"StatAssigned {assigned} -> {Riders.StatAssigned}");
            WorldParty second = BBand(x, x.t, x.u, true);
            BExpect("b1", second.lw_figureId == -1, $"a second band took the rider too ({second.lw_figureId})");
            BExpect("b1", Riders.PartyOf(w) == band, "the rider moved to the second band");
        }

        /// <summary>b2: who rides.</summary>
        private static void B2(BX x)
        {
            Figure w = BW(x, x.t);
            Pawn colonist = BColonist(x);
            w.nemesis = colonist;
            w.avenges = "the fallen";
            BExpect("b2", w.FeudOpen, "precondition: the feud is not open");
            WorldParty feud = BBand(x, x.t, x.u, true);
            BExpect("b2", feud.lw_figureId == -1, $"a warlord sworn to a feud rides ({feud.lw_figureId})");
            w.nemesis = null;
            w.avenges = null;
            WorldParty hired = BBand(x, x.t, x.u, false);
            BExpect("b2", hired.lw_figureId == -1, $"a band launched without a rider has one ({hired.lw_figureId})");
            // Another faction's band from a conquered town (T): nobody rides.
            float bar = Mathf.Max(100f, Tuning.T.warlordMinPoints);
            if (Tuning.T.warlordMinPoints > 100f)
            {
                WorldParty weak = BBand(x, x.t, x.u, true, 100f);
                BExpect("b2", weak.lw_figureId == -1 && !Riders.Riding(w), $"a band below the warlord bar carries the warlord ({weak.lw_figureId})");
                weak.lw_figureId = w.id; // as 0.5.2 and 0.6.0-rc saves have it
                Riders.Reconcile(x.comp);
                BExpect("b2", weak.lw_figureId == -1, "a saved rider of a band below the bar was not freed");
            }
            x.tl.garrison += bar;
            x.ul.garrison += bar;
            WorldParty foreign = Military.LaunchBand(x.comp, x.ps, x.tl, x.ul, bar, withRider: true).party;
            if (foreign != null) x.bands.Add(foreign);
            BExpect("b2", foreign == null && !Riders.Riding(w), $"a band of another faction from T took T's warlord ({foreign?.lw_figureId})");
            // A conquered town keeps its id: P's town U with F's old warlord of it.
            Figure old = BW(x, x.u, of: x.f);
            WorldParty conquered = Military.LaunchBand(x.comp, x.ps, x.ul, x.tl, bar, withRider: true).party;
            if (conquered != null) x.bands.Add(conquered);
            BExpect("b2", conquered != null && conquered.lw_figureId == -1, $"the old owner's warlord rides with the new owner's band ({conquered?.lw_figureId}, {old.id})");
            WorldParty bare = BBand(x, x.t, x.u, false, bar);
            LivingWorldMod.Stored.bounties = false;
            ulong rand = ARand();
            bool assigned = Riders.Assign(bare, x.t);
            BExpect("b2", !assigned && bare.lw_figureId == -1, "with riders off a warlord rode");
            BExpect("b2", ARand() == rand, "Assign drew a random number");
            LivingWorldMod.Stored.bounties = true;
            rand = ARand();
            Riders.Assign(bare, x.t);
            BExpect("b2", ARand() == rand, "Assign drew a random number (on)");
        }

        private static IncidentParms BRaid(BX x)
        {
            IncidentParms raid = StorytellerUtility.DefaultParmsNow(IncidentCategoryDefOf.ThreatBig, x.map);
            raid.faction = x.f;
            raid.points = 500f;
            raid.raidArrivalMode = PawnsArrivalModeDefOf.EdgeWalkIn;
            raid.raidStrategy = RaidStrategyDefOf.ImmediateAttack;
            return raid;
        }

        /// <summary>b3: a colony raid.</summary>
        private static void B3(BX x)
        {
            Figure w = BW(x, x.t, renowned: true);
            x.tl.garrison += 3000f;
            WorldParty ride = BBand(x, x.t, x.u, true);
            BExpect("b3", ride.lw_figureId == w.id, "precondition: the warlord does not ride");
            IncidentParms raid = BRaid(x);
            Bridge.PreferredSource[x.f.loadID] = x.t.ID;
            HashSet<Letter> before = new HashSet<Letter>(Find.LetterStack.LettersListForReading);
            bool sent = Bridge.TryDispatchRaid(IncidentDefOf.RaidEnemy, raid);
            if (!sent) throw new BSkip("no war band could set out");
            WorldParty party = WorldParty.All.FirstOrDefault(p => p.deferredParms == raid);
            BExpect("b3", party != null && party.lw_figureId == -1, $"a warlord on the road led a colony raid ({party?.lw_figureId})");
            BExpect("b3", System.Math.Abs(raid.points - 500f) < 1f, $"the raid's points {raid.points}");
            string named = Find.LetterStack.LettersListForReading.Where(l => !before.Contains(l)).Select(l => (l as ChoiceLetter)?.Text.ToString() ?? "").FirstOrDefault(t => t.Contains(w.name));
            BExpect("b3", named == null, "the raid's letter names the warlord who is on the road");
            party?.Disband();
            ride.Disband();
            raid = BRaid(x);
            Bridge.PreferredSource[x.f.loadID] = x.t.ID;
            sent = Bridge.TryDispatchRaid(IncidentDefOf.RaidEnemy, raid);
            if (!sent) throw new BSkip("no war band could set out the second time");
            party = WorldParty.All.FirstOrDefault(p => p.deferredParms == raid);
            BExpect("b3", party != null && party.lw_figureId == w.id, $"the free warlord did not lead the raid ({party?.lw_figureId}, {w.id})");
            BExpect("b3", System.Math.Abs(raid.points - 500f * Careers.DreadWarlordPoints) < 1f, $"a dread warlord's raid has {raid.points} points");
            party?.Disband();
            // Danger as vanilla: he still leads, with the storyteller's points and no more.
            WorldDanger danger = LivingWorldMod.Stored.worldDanger;
            try
            {
                LivingWorldMod.Stored.worldDanger = WorldDanger.AsVanilla;
                raid = BRaid(x);
                Bridge.PreferredSource[x.f.loadID] = x.t.ID;
                sent = Bridge.TryDispatchRaid(IncidentDefOf.RaidEnemy, raid);
                if (!sent) throw new BSkip("no war band could set out the third time");
                party = WorldParty.All.FirstOrDefault(p => p.deferredParms == raid);
                BExpect("b3", party?.lw_figureId == w.id && System.Math.Abs(raid.points - 500f) < 1f, $"danger as vanilla: led by {party?.lw_figureId}, {raid.points} points");
                party?.Disband();
            }
            finally { LivingWorldMod.Stored.worldDanger = danger; }
        }

        /// <summary>b4: no retirement on the road.</summary>
        private static void B4(BX x)
        {
            Figure w = BW(x, x.t);
            w.pawn.ageTracker.AgeBiologicalTicks = (long)(70f * GenDate.TicksPerYear);
            WorldParty ride = BBand(x, x.t, x.u, true);
            BExpect("b4", Riders.Riding(w), "precondition: the warlord does not ride");
            Careers.TestRetireNow = true;
            Careers.DailyCheck(x.comp);
            BExpect("b4", w.status == FigureStatus.Active, $"a warlord retired on the road ({w.status})");
            ride.Disband();
            Careers.TestRetireNow = true;
            Careers.DailyCheck(x.comp);
            BExpect("b4", w.status == FigureStatus.Retired, $"the warlord at home did not retire ({w.status})");
        }

        private static Pawn BEnemy(BX x) => BEnemies(x, 1)[0];

        private static List<Pawn> BEnemies(BX x, int n)
        {
            var list = new List<Pawn>();
            for (int i = 0; i < n; i++)
            {
                Pawn p = BFresh(x, x.f);
                GenSpawn.Spawn(p, BEdge(x), x.map);
                list.Add(p);
            }
            return list;
        }

        private static IncidentContext BContext(BX x, int partyId, int figureId, float points = 0f) => new IncidentContext
        {
            kind = ContextKind.Raid, originId = x.t.ID, originName = x.t.Label, factionId = x.f.loadID, partyId = partyId, lw_figureId = figureId, points = points, createdTicks = BNow, mapLabel = x.map.Parent?.Label,
        };

        private static Lord BEncounterLord(BX x, IncidentContext ctx)
        {
            Lord lord = Interception.MakeEncounterLord(x.f, x.map, BEnemies(x, Tuning.T.warlordMinFighters), ctx);
            x.lords.Add(lord);
            return lord;
        }

        /// <summary>b5: an encounter.</summary>
        private static void B5(BX x)
        {
            Figure w = BW(x, x.t);
            WorldParty riderless = BBand(x, x.t, x.u, false);
            int swapped = Riders.StatSwapped;
            Bounty posted = BPost(x, w);
            Messages.Clear();
            Lord lord = BEncounterLord(x, BContext(x, riderless.ID, w.id, Tuning.T.warlordMinPoints));
            BExpect("b5", w.pawn.Spawned && w.pawn.GetLord() == lord, "the rider is not in the lord on the map");
            BExpect("b5", Riders.StatSwapped == swapped + 1, $"StatSwapped {swapped} -> {Riders.StatSwapped}");
            // the message shows the name without its colour
            string here = "LW_BountyTargetHere".Translate(w.pawn.Named("PAWN"), posted.posterName.Named("POSTER"), posted.reward.Named("SILVER")).Resolve().StripTags();
            BExpect("b5", BMsg(here) == 1, $"the message that the target of a bounty is on the map: {BMsg(here)}");
            BClean(x, "b5");
            BSetup(x);
            w = BW(x, x.t);
            riderless = BBand(x, x.t, x.u, false);
            int figures = x.comp.figures.Count;
            lord = BEncounterLord(x, BContext(x, riderless.ID, -1));
            BExpect("b5", !w.pawn.Spawned && w.pawn.GetLord() == null, "the town's warlord came with a riderless band's group");
            BExpect("b5", x.comp.figures.Count == figures, $"a figure was registered ({figures} -> {x.comp.figures.Count})");
            BClean(x, "b5");
            BSetup(x);
            w = BW(x, x.t);
            WorldParty ride = BBand(x, x.t, x.u, true);
            BExpect("b5", Riders.Riding(w), "precondition: the warlord does not ride");
            figures = x.comp.figures.Count;
            lord = BEncounterLord(x, BContext(x, -1, -1));
            BExpect("b5", !w.pawn.Spawned && w.pawn.GetLord() == null, "a warlord on the road came with a group that came the vanilla way");
            BExpect("b5", x.comp.figures.Count == figures, $"a figure was registered ({figures} -> {x.comp.figures.Count})");
            Caravan caravan = BCaravan(x);
            Interception.TestNoMap = true;
            bool met = Interception.Encounter(ride, caravan);
            Interception.TestNoMap = false;
            if (!met) throw new BSkip("the band's group could not be made");
            BExpect("b5", Interception.LastContext != null && Interception.LastContext.lw_figureId == w.id, $"the encounter's context carries {Interception.LastContext?.lw_figureId}, the rider is {w.id}");
        }

        /// <summary>b6: release.</summary>
        private static void B6(BX x)
        {
            Figure w = BW(x, x.t);
            WorldParty band = BBand(x, x.t, x.u, true);
            BExpect("b6", Riders.Riding(w), "precondition: the warlord does not ride");
            band.Disband();
            BExpect("b6", !Riders.Riding(w) && w.Available, $"after the band was disbanded: riding {Riders.Riding(w)}, available {w.Available}");
            WorldParty home = BBand(x, x.t, x.u, true);
            BExpect("b6", home.lw_figureId == w.id, "precondition: the warlord does not ride again");
            home.phase = PartyPhase.Returning;
            home.Tile = x.t.Tile;
            home.kind.Worker.ArrivedHome(home);
            home.Disband();
            BExpect("b6", !Riders.Riding(w) && w.Available, "the warlord rides with a band that came home");
            // Captured at home while riding: freed at once, and not riding again when set free.
            WorldParty again = BBand(x, x.t, x.u, true);
            BExpect("b6", again.lw_figureId == w.id, "precondition: the warlord does not ride a third time");
            BCapture(x, w.pawn);
            BExpect("b6", again.lw_figureId == -1, $"a captured rider still rides ({again.lw_figureId})");
            w.pawn.guest.SetGuestStatus(null);
            BExpect("b6", again.lw_figureId == -1 && !Riders.Riding(w), "a freed warlord rides again of their own accord");
            WorldParty ghost = BBand(x, x.t, x.u, false);
            ghost.lw_figureId = 9876543;
            Riders.Reconcile(x.comp);
            BExpect("b6", ghost.lw_figureId == -1, $"a rider nobody listed is still carried ({ghost.lw_figureId})");
            // The list full: a rider, and the target of a bounty, are not forgotten.
            BClean(x, "b6");
            BSetup(x);
            w = BW(x, x.t);
            BBand(x, x.t, x.u, true);
            BExpect("b6", Riders.Riding(w), "precondition: the warlord does not ride (the list)");
            BPrune(x, w);
            BExpect("b6", x.comp.figures.Contains(w), "a rider was forgotten with the list full");
            BClean(x, "b6");
            BSetup(x);
            w = BW(x, x.t);
            BPost(x, w);
            BPrune(x, w);
            BExpect("b6", x.comp.figures.Contains(w), "the target of a bounty was forgotten with the list full");
        }

        /// <summary>The list is full, W the least remarkable: one more is registered.</summary>
        private static void BPrune(BX x, Figure w)
        {
            LivingWorldComponent comp = x.comp;
            comp.figures.RemoveAll(f => f != w && f.status != FigureStatus.Active); // the dead would be forgotten first and the list would
            // not be full
            comp.figures.Remove(w);
            comp.figures.Insert(0, w);
            w.visits = 0;
            w.deeds.Clear();
            foreach (Figure f in comp.figures)
                if (f != w) f.visits += 100; // restored by the clean-up
            comp.figures.Insert(1, new Figure { id = comp.NextId(), role = FigureRole.Traveller, status = FigureStatus.Active, name = "filler" });
            while (comp.figures.Count < Figures.MaxFigures) comp.figures.Add(new Figure { id = comp.NextId(), role = FigureRole.Traveller, status = FigureStatus.Active, name = "filler", visits = 100 });
            Pawn extra = BFresh(x, x.t.Faction);
            Find.WorldPawns.PassToWorld(extra, PawnDiscardDecideMode.KeepForever);
            Figures.Register(extra, FigureRole.Traveller, x.t);
        }

        /// <summary>b7: a posting.</summary>
        private static void B7(BX x)
        {
            Figure w = BW(x, x.t, renowned: true);
            w.visits = 50;
            LivingWorldTuningDef t = Tuning.T;
            t.bountyMin = 50;
            t.bountyMax = 100000;
            t.bountyThreatFactor = 40f; // the colony's threat points are few at the start: scaled so that the factor for a dread warlord
            // shows
            BStance(x.p, 100, false);
            WorldParty band = BBand(x, x.t, x.u, true);
            BExpect("b7", Riders.Riding(w), "precondition: the warlord does not ride");
            List<(Figure target, Faction poster, int reward)> candidates = Bounties.Candidates(x.comp, x.map);
            if (candidates.Count == 0 || candidates[0].target != w)
                throw new System.Exception($"precondition: the first candidate is {candidates.FirstOrDefault().target?.name ?? "none"}, not the warlord (hostile F {x.f.HostileTo(Faction.OfPlayer)}, P goodwill {x.p.PlayerGoodwill}, P hostile {x.p.HostileTo(Faction.OfPlayer)}, " +
                                           $"reward {Bounties.Reward(w, x.p, x.map)}, treasury {BTreasury(x.p)}, alive {w.Alive}, war {Diplomacy.ActiveWar(x.comp, x.p, x.f) != null}, min {t.bountyMin}, range {t.bountyRange}, points {StorytellerUtility.DefaultThreatPointsNow(x.map)})");
            Faction poster = candidates[0].poster;
            float treasury = BTreasury(poster);
            int oracle = Mathf.FloorToInt(Mathf.Min(Mathf.Clamp(StorytellerUtility.DefaultThreatPointsNow(x.map) * t.bountyThreatFactor * 1.2f, 50f, 100000f), 0.3f * treasury) / 50f) * 50;
            HashSet<Letter> letters = new HashSet<Letter>(Find.LetterStack.LettersListForReading);
            int now = BNow, posted = Bounties.StatPosted;
            // The same warlord and poster with a certain roll: nobody asks in the colony's first days.
            float chance = t.bountyChancePerDay;
            try
            {
                t.bountyChancePerDay = 1f;
                Find.TickManager.DebugSetTicksGame(Neighbourhood.FirstDays * GenDate.TicksPerDay - 1);
                Bounties.DailyCheck(x.comp);
                BExpect("b7", x.comp.bounties.Count == 0 && Bounties.StatPosted == posted, "a bounty was posted in the colony's first days");
            }
            finally
            {
                t.bountyChancePerDay = chance;
                Find.TickManager.DebugSetTicksGame(now);
            }
            Bounties.TestPostNow = true;
            Bounties.DailyCheck(x.comp);
            Bounty b = Bounties.For(w);
            if (b == null)
            {
                problems.Add($"b7: no bounty was posted ({x.comp.bounties.Count} records, candidates {candidates.Count})");
                return;
            }
            BExpect("b7", x.comp.bounties.Count == 1 && b.phase == BountyPhase.Open && b.posterId == poster.loadID && b.deadlineTick == now + 60 * GenDate.TicksPerDay, $"phase {b.phase}, poster {b.posterId}/{poster.loadID}, deadline {b.deadlineTick - now}, records {x.comp.bounties.Count}");
            BExpect("b7", b.reward == oracle && b.reward >= 50, $"reward {b.reward}, oracle {oracle}");
            BExpect("b7", System.Math.Abs(BTreasury(poster) - (treasury - b.reward)) < 0.01f, $"the poster's treasury {treasury} -> {BTreasury(poster)}, reward {b.reward}");
            BExpect("b7", Bounties.StatPosted == posted + 1, $"StatPosted {posted} -> {Bounties.StatPosted}");
            List<Letter> made = Find.LetterStack.LettersListForReading.Where(l => !letters.Contains(l)).ToList();
            BExpect("b7", made.Count == 1, $"{made.Count} letters");
            if (made.Count == 1)
            {
                string text = (made[0] as ChoiceLetter)?.Text.ToString() ?? "";
                BExpect("b7", text.Contains(w.name) && text.Contains("rides with a war band")
                    && !text.Contains(x.t.Label) && !text.Contains(x.u.Label),
                    $"the letter must identify the rider without either private town: {text}");
                BExpect("b7", made[0].lookTargets != null && made[0].lookTargets.targets.Any(g => g.WorldObject == band), "the letter's look target is not the band");
            }
        }

        /// <summary>b8: refusals (and a world with no candidate draws nothing).</summary>
        private static void B8(BX x)
        {
            LivingWorldComponent comp = x.comp;
            LivingWorldTuningDef t = Tuning.T;
            Figure w = BW(x, x.t, renowned: true);
            w.visits = 50;
            bool Offered(Figure target, Faction poster) => Bounties.Candidates(comp, x.map).Any(c => c.target == target && (poster == null || c.poster == poster));
            BExpect("b8", Offered(w, x.p), "precondition: the warlord is not offered by P");
            BStance(x.p, -80, true);
            BExpect("b8", !Offered(w, x.p), "a hostile poster");
            BStance(x.p, 50, false);
            x.war.ended = true;
            BExpect("b8", !Offered(w, x.p), "a poster at no war with F");
            x.war.ended = x.warEnded;
            BStance(x.f, 0, false);
            BExpect("b8", !Offered(w, null), "a target of a faction that is not hostile");
            BStance(x.f, -100, true);
            var client = new TributaryRecord { id = comp.NextId(), settlementId = x.u.ID, state = TributaryState.Held, clientFactionId = x.p.loadID };
            comp.tributaries.Add(client);
            BExpect("b8", !Offered(w, x.p), "a poster that is the colony's client");
            comp.tributaries.Remove(client);
            w.status = FigureStatus.Captured;
            BExpect("b8", !Offered(w, null), "a captive");
            w.status = FigureStatus.Active;
            x.f.leader = w.pawn;
            BExpect("b8", !Offered(w, null), "the faction's leader");
            x.f.leader = x.fLeader;
            Figure present = BW(x, x.t);
            BSpawn(x, present.pawn);
            BExpect("b8", !Offered(present, null), "a figure standing on the colony map was offered");
            HashSet<Letter> beforePresent = new HashSet<Letter>(Find.LetterStack.LettersListForReading);
            Bounty presentBounty = Bounties.Post(present, x.p, 50);
            Letter presentLetter = Find.LetterStack.LettersListForReading.FirstOrDefault(l => !beforePresent.Contains(l));
            string presentText = (presentLetter as ChoiceLetter)?.Text.ToString() ?? "";
            BExpect("b8", presentText.Contains("is not out with a war band") && !presentText.Contains(" is at "),
                $"a spawned figure was described as at home: {presentText}");
            comp.bounties.Remove(presentBounty);
            x.ps.treasury += presentBounty.reward;
            foreach (Letter l in Find.LetterStack.LettersListForReading.Where(l => !beforePresent.Contains(l)).ToList()) Find.LetterStack.RemoveLetter(l);
            Bounty open = BPost(x, w);
            BExpect("b8", !Offered(w, null), "a target with a bounty open");
            comp.bounties.Remove(open);
            x.ps.treasury += open.reward;
            Figure w2 = BW(x, x.t), w3 = BW(x, x.t);
            Bounty one = BPost(x, w2), two = BPost(x, w3);
            BExpect("b8", !Offered(w, x.p), "a poster with a bounty of its own open");
            Bounties.TestPostNow = true;
            Bounties.DailyCheck(comp);
            BExpect("b8", Bounties.For(w) == null && comp.bounties.Count == 2, $"two open and a third was posted ({comp.bounties.Count})");
            comp.bounties.Clear();
            x.ps.treasury = 20000f;
            comp.lastBountyTick = BNow - 5 * GenDate.TicksPerDay;
            Bounties.TestPostNow = true;
            Bounties.DailyCheck(comp);
            BExpect("b8", Bounties.For(w) == null, "posted before the gap passed");
            comp.lastBountyTick = x.lastBounty;
            x.ps.treasury = 100f;
            BExpect("b8", !Offered(w, x.p), "a poster too poor to pay the least");
            x.ps.treasury = 20000f;
            t.bountyMinGoodwill = 101;
            t.bountyChancePerDay = 0.5f;
            ulong rand = ARand();
            Bounties.DailyCheck(comp);
            BExpect("b8", ARand() == rand, "a daily check with no candidate drew a random number");
            BExpect("b8", comp.bounties.Count == 0, "posted with no candidate");
        }

        /// <summary>b9: a kill pays.</summary>
        private static void B9(BX x)
        {
            Figure w = BW(x, x.t);
            Bounty b = BPost(x, w);
            BSpawn(x, w.pawn);
            Pawn colonist = BColonist(x);
            float treasury = BTreasury(x.p);
            int goodwill = x.p.PlayerGoodwill, pods = BPods(x), paid = BChron(x.comp, "LW_BountyPaid"), fell = BChron(x.comp, "LW_WarlordFell");
            BKill(w.pawn, colonist);
            BExpect("b9", w.status == FigureStatus.Dead, $"precondition: the warlord is {w.status}");
            BExpect("b9", Bounties.For(w) == null && !x.comp.bounties.Contains(b), "the bounty is still on the record");
            BExpect("b9", Bounties.LastPayment != null && Bounties.LastPayment.Sum(s => s.stackCount) == b.reward, $"payment {Bounties.LastPayment?.Sum(s => s.stackCount)} of {b.reward}");
            BExpect("b9", BPods(x) == pods + 1, $"drop pods {pods} -> {BPods(x)}");
            BExpect("b9", x.p.PlayerGoodwill == goodwill + 10, $"goodwill {goodwill} -> {x.p.PlayerGoodwill}");
            BExpect("b9", BChron(x.comp, "LW_BountyPaid") == paid + 1, $"LW_BountyPaid {paid} -> {BChron(x.comp, "LW_BountyPaid")}");
            BExpect("b9", BChron(x.comp, "LW_WarlordFell") == fell + 1, $"LW_WarlordFell {fell} -> {BChron(x.comp, "LW_WarlordFell")}");
            BExpect("b9", System.Math.Abs(BTreasury(x.p) - treasury) < 0.01f, $"the poster's treasury {treasury} -> {BTreasury(x.p)}");
        }

        /// <summary>b10: not the colony's kill.</summary>
        private static void B10(BX x)
        {
            Figure w = BW(x, x.t);
            float before = BTreasury(x.p);
            Bounty b = BPost(x, w);
            Messages.Clear();
            int paid = BChron(x.comp, "LW_BountyPaid");
            BKill(w.pawn, null);
            BExpect("b10", Bounties.For(w) == null, "the bounty is still on the record");
            BExpect("b10", Bounties.LastPayment == null && BChron(x.comp, "LW_BountyPaid") == paid, "a death elsewhere was paid");
            BExpect("b10", System.Math.Abs(BTreasury(x.p) - before) < 0.01f, $"the poster's treasury {before} -> {BTreasury(x.p)}");
            BExpect("b10", BMsg(BEndText(x, b, "FellElsewhere")) == 1, "no message that the warlord fell elsewhere");
        }

        /// <summary>b11: the bounty is rechecked at the kill.</summary>
        private static void B11(BX x)
        {
            Figure w = BW(x, x.t);
            float before = BTreasury(x.p);
            Bounty b = BPost(x, w);
            BSpawn(x, w.pawn);
            Pawn colonist = BColonist(x);
            BStance(x.p, -80, true);
            Messages.Clear();
            BKill(w.pawn, colonist);
            BExpect("b11", Bounties.LastPayment == null, "a hostile poster paid");
            BExpect("b11", Bounties.For(w) == null && BMsg(BEndText(x, b, "PosterHostile")) == 1, "the bounty did not end as PosterHostile");
            BExpect("b11", System.Math.Abs(BTreasury(x.p) - before) < 0.01f, $"the poster's treasury {before} -> {BTreasury(x.p)}");
        }

        /// <summary>b12: due, once.</summary>
        private static void B12(BX x)
        {
            Figure w = BW(x, x.t);
            Bounty b = BPost(x, w);
            BSpawn(x, w.pawn);
            Pawn colonist = BColonist(x);
            Bounties.TestNoHome = true;
            int pods = BPods(x), paid = BChron(x.comp, "LW_BountyPaid");
            Messages.Clear();
            BKill(w.pawn, colonist);
            BExpect("b12", x.comp.bounties.Contains(b) && b.phase == BountyPhase.Due, $"phase {b.phase}, listed {x.comp.bounties.Contains(b)}");
            BExpect("b12", BPods(x) == pods && Bounties.LastPayment == null, "paid with no home map");
            List<Matter> due = OpenMatters.Build(BNow).Where(m => m.kind == MatterKind.Bounty && m.sortId == b.id).ToList();
            BExpect("b12", due.Count == 1 && due[0].what == "LW_Matter_BountyDue".Translate(b.posterName.Named("POSTER"), b.reward.Named("SILVER"), b.name.Named("NAME")).Resolve() && !due[0].urgent, $"the due row: {due.Count} rows{(due.Count == 1 ? $", text '{due[0].what}', urgent {due[0].urgent}" : "")}");
            string owed = "LW_BountyOwed".Translate(b.posterName.Named("POSTER"), b.reward.Named("SILVER"), b.name.Named("NAME")).Resolve();
            BExpect("b12", BMsg(owed) == 1, "no message that the silver is owed");
            Bounties.TestNoHome = false;
            Bounties.DailyCheck(x.comp);
            BExpect("b12", !x.comp.bounties.Contains(b) && BPods(x) == pods + 1 && BChron(x.comp, "LW_BountyPaid") == paid + 1, $"after the daily check: listed {x.comp.bounties.Contains(b)}, pods {BPods(x) - pods}, paid {BChron(x.comp, "LW_BountyPaid") - paid}");
            Bounties.DailyCheck(x.comp);
            bool again = Bounties.TryPay(b);
            BExpect("b12", !again && BPods(x) == pods + 1 && BChron(x.comp, "LW_BountyPaid") == paid + 1, $"paid twice: pods {BPods(x) - pods}, chronicle {BChron(x.comp, "LW_BountyPaid") - paid}, TryPay {again}");
        }

        /// <summary>b13: a capture.</summary>
        private static void B13(BX x)
        {
            Figure w = BW(x, x.t);
            Bounty b = BPost(x, w);
            int now = BNow;
            BCapture(x, w.pawn);
            PrisonerRecord r = Prisoners.RecordOf(w.pawn);
            BExpect("b13", r != null && r.lw_kind == HostageKind.Warlord, $"the record: {(r == null ? "none" : r.lw_kind.ToString())}");
            BExpect("b13", b.phase == BountyPhase.Held, $"phase {b.phase}");
            BExpect("b13", r != null && b.heldTick == r.capturedTick && b.heldUntil == now + 15 * GenDate.TicksPerDay, $"heldTick {b.heldTick}, heldUntil {b.heldUntil - now}");
            List<ChoiceLetter_BountyHandOver> letters = BHandLetters();
            BExpect("b13", letters.Count == 1 && letters[0].bountyId == b.id && letters[0].prisoner == w.pawn, $"{letters.Count} hand-over letters");
            if (letters.Count == 1) BExpect("b13", Bounties.HandOverBlocked(letters[0]) == null, $"the hand-over is blocked: {Bounties.HandOverBlocked(letters[0])}");
        }

        /// <summary>b14: hand over.</summary>
        private static void B14(BX x)
        {
            (Figure w, Bounty b, ChoiceLetter_BountyHandOver letter) = BHeld(x);
            x.comp.revenge.Add(new PendingRevenge { factionId = x.f.loadID, homeId = x.t.ID, fireTicks = BNow, lw_rescuePawn = w.pawn.thingIDNumber });
            float grudge = Diplomacy.GrudgeAgainst(x.fs, Faction.OfPlayer);
            int pods = BPods(x), handed = BChron(x.comp, "LW_BountyHandedOver"), paid = BChron(x.comp, "LW_BountyPaid"), statHanded = Bounties.StatHandedOver, statPaid = Bounties.StatPaid;
            Pawn pawn = w.pawn;
            Bounties.HandOver(letter);
            BExpect("b14", w.status == FigureStatus.Gone, $"the figure is {w.status}");
            BExpect("b14", Prisoners.RecordOf(pawn) == null && pawn.Discarded, $"record {Prisoners.RecordOf(pawn) != null}, discarded {pawn.Discarded}");
            BExpect("b14", System.Math.Abs(Diplomacy.GrudgeAgainst(x.fs, Faction.OfPlayer) - (grudge + 25f)) < 0.01f, $"F's grudge {grudge} -> {Diplomacy.GrudgeAgainst(x.fs, Faction.OfPlayer)}");
            BExpect("b14", BChron(x.comp, "LW_BountyHandedOver") == handed + 1 && BChron(x.comp, "LW_BountyPaid") == paid, $"chronicle: handed over {BChron(x.comp, "LW_BountyHandedOver") - handed}, paid {BChron(x.comp, "LW_BountyPaid") - paid}");
            BExpect("b14", HRescuesOf(x, pawn.thingIDNumber) == 0, "a rescue of the handed-over captive is still pending");
            BExpect("b14", Bounties.LastPayment != null && Bounties.LastPayment.Sum(s => s.stackCount) == b.reward && BPods(x) == pods + 1, $"payment {Bounties.LastPayment?.Sum(s => s.stackCount)}, pods {BPods(x) - pods}");
            BExpect("b14", Bounties.StatHandedOver == statHanded + 1 && Bounties.StatPaid == statPaid, $"StatHandedOver {Bounties.StatHandedOver - statHanded}, StatPaid {Bounties.StatPaid - statPaid}");
            BExpect("b14", !x.comp.bounties.Contains(b), "the bounty is still listed");
            Bounties.HandOver(letter);
            BExpect("b14", BPods(x) == pods + 1, "handed over twice, paid twice");
            Figure w2 = BW(x, x.t);
            Bounty b2 = BPost(x, w2);
            BCapture(x, w2.pawn);
            ChoiceLetter_BountyHandOver letter2 = BHandLetters().FirstOrDefault(l => l.bountyId == b2.id);
            if (letter2 == null) throw new System.Exception("precondition: no hand-over letter for the second warlord");
            Caravan caravan = BCaravan(x, w2.pawn);
            string notHere = "LW_RansomNotHere".Translate().Resolve();
            DiaOption hand = letter2.Choices.FirstOrDefault(o => HText(o).StartsWith("Hand"));
            BExpect("b14", Bounties.HandOverBlocked(letter2) == "LW_RansomNotHere" && hand != null && hand.disabled && hand.disabledReason == notHere, $"in a caravan: blocked {Bounties.HandOverBlocked(letter2)}, option {(hand == null ? "missing" : hand.disabled ? hand.disabledReason : "enabled")}");
            int before = BPods(x);
            Bounties.HandOver(letter2);
            BExpect("b14", BPods(x) == before && x.comp.bounties.Contains(b2) && w2.status != FigureStatus.Gone, "a captive in a caravan was handed over");
            RoadChecks.DisposeCaravan(caravan);
            x.caravans.Clear();
            (Figure w3, Bounty b3, ChoiceLetter_BountyHandOver letter3) = BHeld(x);
            letter3.heldTick -= 1;
            BExpect("b14", Bounties.HandOverBlocked(letter3) == "LW_BountyOff", $"an older letter: blocked {Bounties.HandOverBlocked(letter3)}");
            int pods3 = BPods(x);
            Bounties.HandOver(letter3);
            BExpect("b14", BPods(x) == pods3 && x.comp.bounties.Contains(b3), "a letter of an older captivity handed the captive over");
        }

        private static int HRescuesOf(BX x, int pawnId) => x.comp.revenge.Count(e => e.lw_rescuePawn == pawnId);

        /// <summary>b15: keep, lapse.</summary>
        private static void B15(BX x)
        {
            (Figure w, Bounty b, ChoiceLetter_BountyHandOver letter) = BHeld(x);
            float before = BTreasury(x.p) + b.reward;
            Bounties.Keep(letter);
            BExpect("b15", !x.comp.bounties.Contains(b), "the bounty is still listed");
            BExpect("b15", System.Math.Abs(BTreasury(x.p) - before) < 0.01f, $"the poster's treasury {before} expected, {BTreasury(x.p)}");
            BExpect("b15", !Find.LetterStack.LettersListForReading.Contains(letter), "the letter is still on the stack");
            BExpect("b15", w.pawn.IsPrisonerOfColony && Prisoners.RecordOf(w.pawn) != null, "the captive is no longer a prisoner");
            float again = BTreasury(x.p);
            Bounty b2 = BPost(x, w);
            Bounties.DailyCheck(x.comp);
            BExpect("b15", b2.phase == BountyPhase.Held, $"the second bounty is {b2.phase} (the daily check of a missed capture)");
            b2.heldUntil = BNow - 1;
            Bounties.DailyCheck(x.comp);
            BExpect("b15", !x.comp.bounties.Contains(b2) && System.Math.Abs(BTreasury(x.p) - again) < 0.01f && BHandLetters().Count == 0, $"after the lapse: listed {x.comp.bounties.Contains(b2)}, treasury {BTreasury(x.p)}/{again}, letters {BHandLetters().Count}");
            // Held again (a captivity the hooks missed) past the first deadline: held anew, not expired.
            Bounty b3 = BPost(x, w);
            Bounties.DailyCheck(x.comp);
            PrisonerRecord record = Prisoners.RecordOf(w.pawn);
            BExpect("b15", b3.phase == BountyPhase.Held && record != null, $"the third bounty is {b3.phase} (the daily check of a missed capture)");
            b3.deadlineTick = BNow - 1;
            if (record != null) record.capturedTick += 1;
            Bounties.DailyCheck(x.comp);
            BExpect("b15", x.comp.bounties.Contains(b3) && b3.phase == BountyPhase.Held && record != null && b3.heldTick == record.capturedTick && BHandLetters().Count(l => l.bountyId == b3.id) == 1,
                $"held anew past the deadline: listed {x.comp.bounties.Contains(b3)}, phase {b3.phase}, held {b3.heldTick}/{record?.capturedTick}, letters {BHandLetters().Count(l => l.bountyId == b3.id)}");
        }

        /// <summary>b16: free again.</summary>
        private static void B16(BX x)
        {
            (Figure w, Bounty b, ChoiceLetter_BountyHandOver letter) = BHeld(x);
            float before = BTreasury(x.p) + b.reward;
            Messages.Clear();
            Prisoners.AcceptRansom(w.pawn, 100, Prisoners.RecordOf(w.pawn).capturedTick);
            HomewardChecks.Abandon(w.pawn);
            string stands = "LW_BountyStands".Translate(b.name.Named("NAME"), b.posterName.Named("POSTER")).Resolve();
            BExpect("b16", !x.comp.bounties.Contains(b) && System.Math.Abs(BTreasury(x.p) - before) < 0.01f, $"a ransom: listed {x.comp.bounties.Contains(b)}, treasury {BTreasury(x.p)}/{before}");
            BExpect("b16", BHandLetters().Count == 0 && BMsg(stands) == 0, $"a ransom: letters {BHandLetters().Count}, 'stands' messages {BMsg(stands)}");
            BExpect("b16", BMsg(BEndText(x, b, "LetGo")) == 1, "a ransom: no message that the colony let them go");
            BClean(x, "b16");
            BSetup(x);
            (w, b, letter) = BHeld(x);
            before = BTreasury(x.p) + b.reward;
            w.pawn.guest.SetGuestStatus(null);
            Prisoners.DailyCheck(x.comp);
            BExpect("b16", !x.comp.bounties.Contains(b) && System.Math.Abs(BTreasury(x.p) - before) < 0.01f && BHandLetters().Count == 0, $"released: listed {x.comp.bounties.Contains(b)}, treasury {BTreasury(x.p)}/{before}");
            BClean(x, "b16");
            BSetup(x);
            // Escaped: the bounty stands; retaken, it is held anew.
            (w, b, letter) = BHeld(x);
            int deadline = b.deadlineTick;
            Messages.Clear();
            Prisoners.Notify_Escaped(w.pawn);
            stands = "LW_BountyStands".Translate(b.name.Named("NAME"), b.posterName.Named("POSTER")).Resolve();
            BExpect("b16", x.comp.bounties.Contains(b) && b.phase == BountyPhase.Open && b.deadlineTick == deadline, $"escaped: listed {x.comp.bounties.Contains(b)}, phase {b.phase}");
            BExpect("b16", BHandLetters().Count == 0 && BMsg(stands) == 1, $"escaped: letters {BHandLetters().Count}, 'stands' messages {BMsg(stands)}");
            BCapture(x, w.pawn);
            PrisonerRecord r = Prisoners.RecordOf(w.pawn);
            BExpect("b16", b.phase == BountyPhase.Held && r != null && b.heldTick == r.capturedTick && BHandLetters().Count == 1 && BHandLetters()[0].heldTick == b.heldTick, $"retaken: phase {b.phase}, held {b.heldTick}/{r?.capturedTick}, letters {BHandLetters().Count}");
            BClean(x, "b16");
            BSetup(x);
            (w, b, letter) = BHeld(x);
            before = BTreasury(x.p) + b.reward;
            x.war.ended = true;
            Messages.Clear();
            Prisoners.Notify_Escaped(w.pawn);
            stands = "LW_BountyStands".Translate(b.name.Named("NAME"), b.posterName.Named("POSTER")).Resolve();
            BExpect("b16", !x.comp.bounties.Contains(b) && BMsg(BEndText(x, b, "PosterPeace")) == 1 && BMsg(stands) == 0 && System.Math.Abs(BTreasury(x.p) - before) < 0.01f, $"war ended: listed {x.comp.bounties.Contains(b)}, 'stands' {BMsg(stands)}");
        }

        /// <summary>b17: died in custody.</summary>
        private static void B17(BX x)
        {
            (Figure w, Bounty b, ChoiceLetter_BountyHandOver letter) = BHeld(x);
            int pods = BPods(x), paid = BChron(x.comp, "LW_BountyPaid");
            BKill(w.pawn, null);
            Prisoners.DailyCheck(x.comp);
            BExpect("b17", !x.comp.bounties.Contains(b) && BPods(x) == pods + 1 && BChron(x.comp, "LW_BountyPaid") == paid + 1, $"a death in custody: listed {x.comp.bounties.Contains(b)}, pods {BPods(x) - pods}, paid {BChron(x.comp, "LW_BountyPaid") - paid}");
            Bounties.DailyCheck(x.comp);
            BExpect("b17", BPods(x) == pods + 1 && BChron(x.comp, "LW_BountyPaid") == paid + 1, "paid twice");
            BClean(x, "b17");
            BSetup(x);
            (w, b, letter) = BHeld(x);
            float before = BTreasury(x.p) + b.reward;
            pods = BPods(x);
            BStance(x.p, -80, true);
            BKill(w.pawn, null);
            Prisoners.DailyCheck(x.comp);
            BExpect("b17", !x.comp.bounties.Contains(b) && BPods(x) == pods && System.Math.Abs(BTreasury(x.p) - before) < 0.01f, $"a hostile poster: listed {x.comp.bounties.Contains(b)}, pods {BPods(x) - pods}, treasury {BTreasury(x.p)}/{before}");
            BExpect("b17", BMsg(BEndText(x, b, "PosterHostile")) == 1, "no message that the poster is hostile");
            // A record whose pawn is gone (destroyed, then through a save): a death in custody still pays; any other end says the target is
            // gone.
            BClean(x, "b17");
            BSetup(x);
            (w, b, letter) = BHeld(x);
            PrisonerRecord gone = Prisoners.RecordOf(w.pawn);
            gone.pawn = null;
            pods = BPods(x);
            paid = BChron(x.comp, "LW_BountyPaid");
            Bounties.Notify_CaptivityEnded(gone, HostageEnd.Died);
            BExpect("b17", !x.comp.bounties.Contains(b) && BPods(x) == pods + 1 && BChron(x.comp, "LW_BountyPaid") == paid + 1, $"a record without its pawn, died: listed {x.comp.bounties.Contains(b)}, pods {BPods(x) - pods}, paid {BChron(x.comp, "LW_BountyPaid") - paid}");
            BClean(x, "b17");
            BSetup(x);
            (w, b, letter) = BHeld(x);
            gone = Prisoners.RecordOf(w.pawn);
            gone.pawn = null;
            before = BTreasury(x.p) + b.reward;
            Messages.Clear();
            Bounties.Notify_CaptivityEnded(gone, HostageEnd.Lost);
            BExpect("b17", !x.comp.bounties.Contains(b) && BMsg(BEndText(x, b, "TargetGone")) == 1 && BHandLetters().Count == 0 && System.Math.Abs(BTreasury(x.p) - before) < 0.01f,
                $"a record without its pawn, lost: listed {x.comp.bounties.Contains(b)}, treasury {BTreasury(x.p)}/{before}, letters {BHandLetters().Count}");
        }

        /// <summary>b18: validity.</summary>
        private static void B18(BX x)
        {
            void One(string end, System.Action<Figure, Bounty> change)
            {
                BClean(x, "b18");
                BSetup(x);
                Figure w = BW(x, x.t);
                float before = BTreasury(x.p);
                Bounty b = BPost(x, w);
                Messages.Clear();
                change(w, b);
                BountyEnd? why = Bounties.Validate(b);
                BExpect("b18", why?.ToString() == end, $"{end}: Validate says {why?.ToString() ?? "valid"}");
                Bounties.DailyCheck(x.comp);
                BExpect("b18", !x.comp.bounties.Contains(b) && System.Math.Abs(BTreasury(x.p) - before) < 0.01f, $"{end}: listed {x.comp.bounties.Contains(b)}, treasury {BTreasury(x.p)}/{before}");
                BExpect("b18", BMsg(BEndText(x, b, end)) == 1, $"{end}: no message");
            }
            One("PosterPeace", (w, b) => x.war.ended = true);
            One("PosterHostile", (w, b) => BStance(x.p, -80, true));
            One("TargetPeace", (w, b) => BStance(x.f, 0, false));
            One("Expired", (w, b) => b.deadlineTick = BNow - 1);
            One("Retired", (w, b) => Careers.Retire(x.comp, w));
            One("TargetGone", (w, b) => w.status = FigureStatus.Gone);
            One("TargetGone", (w, b) => x.f.leader = w.pawn);
            One("FellElsewhere", (w, b) => w.status = FigureStatus.Dead);
            // A faction that is defeated has no war to make peace in.
            One("TargetGone", (w, b) =>
            {
                x.war.ended = true;
                x.f.defeated = true;
            });
            x.f.defeated = false;
        }

        /// <summary>b19: off, history, removal.</summary>
        private static void B19(BX x)
        {
            Figure w = BW(x, x.t);
            WorldParty band = BBand(x, x.t, x.u, true);
            float before = BTreasury(x.p);
            Bounty b = BPost(x, w);
            Messages.Clear();
            LivingWorldMod.Stored.bounties = false;
            ulong rand = ARand();
            Bounties.DailyCheck(x.comp);
            BExpect("b19", x.comp.bounties.Count == 0 && System.Math.Abs(BTreasury(x.p) - before) < 0.01f, $"off: {x.comp.bounties.Count} bounties, treasury {BTreasury(x.p)}/{before}");
            BExpect("b19", BMsg(BEndText(x, b, "Off")) == 0 && BLive().Count(m => m.text.Contains(b.name)) == 0, "off: a message");
            BExpect("b19", band.lw_figureId == -1, $"off: the band still carries {band.lw_figureId}");
            BExpect("b19", ARand() == rand, "off: a random number was drawn");
            LivingWorldMod.Stored.bounties = true;
            BW(x, x.t, renowned: true).visits = 50;
            Bounties.TestPostNow = true;
            using (SimClock.History(-5 * GenDate.TicksPerDay))
                Bounties.DailyCheck(x.comp);
            BExpect("b19", x.comp.bounties.Count == 0, "a bounty was posted in history");
            Bounty again = BPost(x, w);
            float poorer = BTreasury(x.p);
            Bounties.Notify_PreparedForRemoval(x.comp);
            BExpect("b19", x.comp.bounties.Count == 0 && System.Math.Abs(BTreasury(x.p) - (poorer + again.reward)) < 0.01f, $"removal: {x.comp.bounties.Count} bounties left, treasury {BTreasury(x.p)}/{poorer + again.reward}");
            var off = (LivingWorldSettings)AccessTools.Field(typeof(LivingWorldMod), "Off").GetValue(null);
            BExpect("b19", !off.bounties, "a save prepared for removal runs with bounties on");
        }

        /// <summary>b20: legibility.</summary>
        private static void B20(BX x)
        {
            Figure w = BW(x, x.t);
            WorldParty band = BBand(x, x.t, x.u, true);
            Bounty b = BPost(x, w);
            List<Matter> rows = OpenMatters.Build(BNow).Where(m => m.kind == MatterKind.Bounty && m.sortId == b.id).ToList();
            BExpect("b20", rows.Count == 1, $"{rows.Count} rows for the open bounty");
            if (rows.Count == 1)
            {
                string rides = "LW_Audit_BountyRides".Translate().Resolve();
                BExpect("b20", rows[0].target.WorldObject == band && rows[0].what.Contains(rides) && !rows[0].what.Contains(x.t.Label) && rows[0].what.Contains(w.name), $"the open row: target {rows[0].target}, text '{rows[0].what}'");
            }
            string inspect = band.GetInspectString();
            BExpect("b20", inspect.Contains(w.name) && inspect.Contains(b.reward.ToString()), $"the band's inspect text: {inspect}");
            BExpect("b20", !Riders.AlertClause(band).NullOrEmpty() && Riders.AlertClause(band).Contains(w.name), "the march alert clause is empty for a band with a rider");
            WorldParty bare = BBand(x, x.t, x.u, false);
            BExpect("b20", Riders.AlertClause(bare) == "" && Riders.InspectLine(bare) == null, "a riderless band has a rider's lines");
            BClean(x, "b20");
            BSetup(x);
            (w, b, ChoiceLetter_BountyHandOver letter) = BHeld(x);
            rows = OpenMatters.Build(BNow).Where(m => m.kind == MatterKind.Bounty && m.sortId == b.id).ToList();
            BExpect("b20", rows.Count == 1 && rows[0].target.Thing == w.pawn && rows[0].what.Contains(b.reward.ToString()) && rows[0].dueTick == b.heldUntil, $"the held row: {rows.Count} rows, {(rows.Count == 1 ? $"target {rows[0].target}, text '{rows[0].what}', due {rows[0].dueTick}/{b.heldUntil}" : "")}");
        }

        /// <summary>b22: a bounty paid where forbidden silver lies is sent by pod to a cell clear of it, not onto the stack.</summary>
        private static void B22(BX x)
        {
            Figure w = BW(x, x.t);
            Bounty b = BPost(x, w, 100);
            IntVec3 spot = DropCellFinder.TradeDropSpot(x.map);
            if (!spot.InBounds(x.map)) throw new BSkip("no trade drop spot on the map");
            Thing locked = ThingMaker.MakeThing(ThingDefOf.Silver);
            locked.stackCount = 50;
            GenSpawn.Spawn(locked, spot, x.map);
            locked.SetForbidden(true, warnOnFail: false);
            var rig = new Harmony(LivingWorldStartup.HarmonyId + ".b22");
            b22Center = IntVec3.Invalid;
            try
            {
                rig.Patch(AccessTools.Method(typeof(DropPodUtility), nameof(DropPodUtility.DropThingsNear),
                    new[] { typeof(IntVec3), typeof(Map), typeof(IEnumerable<Thing>), typeof(int), typeof(bool), typeof(bool), typeof(bool), typeof(bool), typeof(bool), typeof(Faction) }),
                    prefix: new HarmonyMethod(typeof(PrisonerChecks), nameof(B22Center)));
                BSpawn(x, w.pawn);
                BKill(w.pawn, BColonist(x));
            }
            finally { rig.UnpatchAll(rig.Id); }
            BExpect("b22", b22Center.IsValid && !b22Center.InHorDistOf(spot, 8f), $"the pay was sent to {b22Center}, near the forbidden stack at {spot}");
            if (!locked.Destroyed) locked.Destroy();
        }

        private static IntVec3 b22Center;
        private static void B22Center(IntVec3 dropCenter) => b22Center = dropCenter;

        // ---- b21: across the save ----

        private static int bBandId = -1, bFigureId = -1, bHeldFigureId = -1, bGoneFigureId = -1, bFactionId = -1, bPosterId = -1, bLetterBounty = -1, bTown = -1;
        private static Bounty bOpen, bHeld;
        private static int bLast;
        private static string bGoneName;
        private static readonly System.Collections.Generic.Dictionary<string, string> bFields = new System.Collections.Generic.Dictionary<string, string>();

        private static string BDescribe(Bounty b) =>
            $"{b.id}/{b.figureId}/{b.factionId}/{b.homeId}/{b.posterId}/{b.reward}/{b.postedTick}/{b.deadlineTick}/{b.heldTick}/{b.heldUntil}/{b.name}/{b.roleLabel}/{b.homeName}/{b.posterName}/{b.phase}";

        private static void BountyBeforeSave()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Map map = Neighbourhood.Home;
            BX x = null;
            try
            {
                x = map == null ? null : BFixture(comp, map);
            }
            catch (System.Exception e)
            {
                problems.Add($"b21: the fixture threw {e.GetType().Name}: {e.Message}");
                Log.Message($"{BT}b21: the fixture threw {e}");
                return;
            }
            if (x == null)
            {
                problems.Add("b21: no fixture to save a bounty for");
                return;
            }
            try
            {
                Figure w1 = BW(x, x.t, renowned: true), w2 = BW(x, x.t), w3 = BW(x, x.t);
                bFactionId = x.f.loadID;
                bPosterId = x.p.loadID;
                bTown = x.t.ID;
                WorldParty band = BBand(x, x.t, x.u, true);
                bBandId = band.ID;
                bFigureId = w1.id;
                bOpen = BPost(x, w1, 1250);
                bOpen.heldTick = 4242;
                bOpen.heldUntil = 8484;
                Bounty held = BPost(x, w2, 750);
                BCapture(x, w2.pawn);
                bHeld = held;
                bHeldFigureId = w2.id;
                ChoiceLetter_BountyHandOver letter = BHandLetters().FirstOrDefault(l => l.bountyId == held.id);
                if (held.phase != BountyPhase.Held || letter == null) throw new System.Exception($"the held bounty is {held.phase}, letter {(letter == null ? "missing" : "there")}");
                bLetterBounty = held.id;
                bFields["open"] = BDescribe(bOpen);
                bFields["held"] = BDescribe(held);
                bFields["letter"] = $"{letter.bountyId}/{letter.heldTick}/{letter.prisoner.thingIDNumber}";
                bLast = comp.lastBountyTick;
                Bounty gone = BPost(x, w3, 600);
                BCapture(x, w3.pawn);
                ChoiceLetter_BountyHandOver goneLetter = BHandLetters().First(l => l.bountyId == gone.id);
                Bounties.HandOver(goneLetter);
                bGoneFigureId = w3.id;
                bGoneName = w3.name;
                if (w3.status != FigureStatus.Gone) throw new System.Exception($"the handed-over figure is {w3.status}");
                // What the save must keep stays out of the clean-up below.
                x.kept.Add(bOpen);
                x.kept.Add(held);
                x.pawns.Remove(w1.pawn);
                x.pawns.Remove(w2.pawn);
                x.pawns.Remove(w3.pawn);
                x.bands.Clear();
                x.partiesBefore.Add(band);
                x.letters.Add(letter);
                x.archive.Add(letter);
                x.recordsBefore.AddRange(comp.prisoners.Where(r => r.pawn == w2.pawn));
                x.figuresBefore.AddRange(comp.figures.Where(f => f.id == w1.id || f.id == w2.id || f.id == w3.id));
                // The chronicle and the poster's treasury go back as they were (the save's own state check compares them).
                foreach (Figure f in comp.figures.Where(f => f.id == w1.id || f.id == w2.id || f.id == w3.id))
                {
                    f.deeds.Clear();
                    x.figureFields[f] = HValueFields(f);
                }
                x.lastBounty = comp.lastBountyTick;
            }
            catch (System.Exception e)
            {
                problems.Add($"b21: before the save {e.GetType().Name}: {e.Message}");
                Log.Message($"{BT}b21: before the save {e}");
            }
            finally
            {
                BSafe("b21", () => BClean(x, "b21"));
                BSafe("b21", () =>
                {
                    // The held captive's record goes back with the fixture's others, and stays.
                    BRestoreWorld(x);
                });
            }
        }

        private static void BountyAfterReload()
        {
            if (bFactionId < 0) return;
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Bounty open = comp.bounties.FirstOrDefault(b => b.figureId == bFigureId), held = comp.bounties.FirstOrDefault(b => b.figureId == bHeldFigureId);
            WorldParty band = WorldParty.All.FirstOrDefault(w => w.ID == bBandId);
            Figure w1 = Figures.ById(bFigureId), w2 = Figures.ById(bHeldFigureId), w3 = Figures.ById(bGoneFigureId);
            ChoiceLetter_BountyHandOver letter = Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_BountyHandOver>().FirstOrDefault(l => l.bountyId == bLetterBounty);
            try
            {
                BExpect("b21", open != null && BDescribe(open) == bFields["open"], $"the open bounty: {(open == null ? "missing" : BDescribe(open))} / {bFields["open"]}");
                BExpect("b21", held != null && BDescribe(held) == bFields["held"], $"the held bounty: {(held == null ? "missing" : BDescribe(held))} / {bFields["held"]}");
                BExpect("b21", letter != null && $"{letter.bountyId}/{letter.heldTick}/{letter.prisoner?.thingIDNumber}" == bFields["letter"], $"the letter: {(letter == null ? "missing" : letter.bountyId + "/" + letter.heldTick + "/" + letter.prisoner?.thingIDNumber)} / {bFields["letter"]}");
                BExpect("b21", comp.lastBountyTick == bLast, $"lastBountyTick {comp.lastBountyTick}/{bLast}");
                BExpect("b21", band != null && band.lw_figureId == bFigureId, $"the band carries {band?.lw_figureId}, the rider is {bFigureId}");
                BExpect("b21", w1 != null && Riders.Riding(w1) && Riders.PartyOf(w1) == band, "the warlord does not ride after the load");
                BExpect("b21", w3 != null && w3.status == FigureStatus.Gone && w3.pawn == null, $"the handed-over figure: {(w3 == null ? "missing" : w3.status + ", pawn " + (w3.pawn == null ? "null" : "set"))}");
                string folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "lw-bounty-" + System.Guid.NewGuid().ToString("N"));
                try
                {
                    LegendsExport.Export(folder);
                }
                catch (System.Exception e)
                {
                    problems.Add($"b21: the legends export threw {e.GetType().Name}: {e.Message}");
                }
                finally
                {
                    if (System.IO.Directory.Exists(folder)) System.IO.Directory.Delete(folder, true);
                }
                bCases++;
            }
            catch (System.Exception e)
            {
                problems.Add($"b21: after the reload {e.GetType().Name}: {e.Message}");
                Log.Message($"{BT}b21: after the reload {e}");
            }
            finally
            {
                BSafe("b21", () =>
                {
                    // The poster's treasury was given back before the save: no refund now.
                    comp.bounties.RemoveAll(b => b.figureId == bFigureId || b.figureId == bHeldFigureId || b.figureId == bGoneFigureId);
                });
                BSafe("b21", () =>
                {
                    if (letter != null)
                    {
                        Find.LetterStack.RemoveLetter(letter);
                        Find.Archive.Remove(letter);
                    }
                    band?.Disband();
                });
                BSafe("b21", () =>
                {
                    comp.prisoners.RemoveAll(r => r.pawn == w2?.pawn);
                    foreach (Figure f in new[] { w1, w2, w3 }) if (f != null) comp.figures.Remove(f);
                    foreach (Pawn p in new[] { w1?.pawn, w2?.pawn }) HDropPawn(p);
                    Figures.ResetCache();
                });
                bFactionId = -1;
            }
            Log.Message($"{BT}cases={bCases}/22");
            if (bRan && bCases != 22) problems.Add($"bounties cases={bCases}/22");
        }
    }
}
