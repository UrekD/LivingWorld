using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>Return of the war dead (specs/war-dead.md): faction F (simulated, hostile to the colony, two spawned
    /// towns T and T2) and a town U of another faction; every case removes what it made and gives back what it changed.</summary>
    public static partial class PrisonerChecks
    {
        private const string DT = "[LivingWorld:test] wardead ";
        private static int dCases;
        private static bool d15LegibilityPassed;
        private static readonly Dictionary<string, bool> deathCaseResults = new();

        private sealed class DX
        {
            public LivingWorldComponent comp;
            public Map map;
            public Faction f;
            public FactionState fs;
            public Settlement t, t2, u;
            public CompSettlementLife tl, t2l;
            public readonly List<Pawn> pawns = new List<Pawn>();
            public readonly List<Caravan> caravans = new List<Caravan>();
            public readonly List<WarDeadRecord> kept = new List<WarDeadRecord>();
            // What the world had before the fixture.
            public HashSet<Letter> letters;
            public HashSet<IArchivable> archive;
            public List<Figure> figuresBefore;
            public Dictionary<Figure, Dictionary<System.Reflection.FieldInfo, object>> figureFields = new Dictionary<Figure, Dictionary<System.Reflection.FieldInfo, object>>();
            public ChronicleLog.State chronicle;
            public readonly List<(object target, Dictionary<System.Reflection.FieldInfo, object> fields)> objects = new List<(object, Dictionary<System.Reflection.FieldInfo, object>)>();
            public List<(Grievance g, float amount, string reason)> grievances;
            public List<Message> messages;
            public HashSet<Window> windows;
            public IncidentContext encounter;
            public (int baseGoodwill, FactionRelationKind kind)[] relations;
            public Dictionary<int, int> feudEnded;
            public List<KeyValuePair<Pawn, Pawn>> hunters;
            public List<Deed> deeds;
            public SimClock.State clock;
            public bool figures, warDead, hostages, prepared, armed;
            public Faction tFaction;
            public Pawn leader;
            public List<PrisonerRecord> recordsBefore;
            public List<WarDeadRecord> warDeadBefore;
            public List<PendingRevenge> revengeBefore;
            public List<QueuedIncident> queuedBefore;
        }

        private static void DExpect(string id, bool ok, string msg)
        {
            if (!ok) problems.Add($"{id}: {msg}");
        }

        private static int DNow => Find.TickManager.TicksGame;

        // ---- The fixture ----

        private static DX DFixture(LivingWorldComponent comp, Map map)
        {
            foreach (Faction f in Find.FactionManager.AllFactionsListForReading)
            {
                if (!FactionState.IsSimulated(f) || f.defeated || f.def.permanentEnemy || comp.StateFor(f) == null) continue;
                List<CompSettlementLife> towns = comp.StateFor(f).settlements.Where(s => s.Active && s.Settlement.Spawned && s.Settlement.Faction == f).ToList();
                if (towns.Count < 2) continue;
                CompSettlementLife tl = towns[0];
                CompSettlementLife t2l = towns.Skip(1).FirstOrDefault(s => s.Settlement.Tile.Layer == tl.Settlement.Tile.Layer && Find.WorldReachability.CanReach(s.Settlement.Tile, tl.Settlement.Tile));
                if (t2l == null) continue;
                Settlement u = Find.WorldObjects.Settlements.FirstOrDefault(s => s.Spawned && s.Faction != null && s.Faction != f && !s.Faction.IsPlayer && s.Faction.def.humanlikeFaction
                                                                                  && s.GetComponent<CompSettlementLife>() != null);
                if (u == null) continue;
                var x = new DX { comp = comp, map = map, f = f, fs = comp.StateFor(f), tl = tl, t2l = t2l, t = tl.Settlement, t2 = t2l.Settlement, u = u };
                DTake(x);
                DSetup(x);
                return x;
            }
            return null;
        }

        private static IEnumerable<FactionRelation> DRelations(DX x) => new[] { x.f.RelationWith(Faction.OfPlayer), Faction.OfPlayer.RelationWith(x.f) };

        /// <summary>What the cases may change, as it is now (the world's own vendettas, captives and open requests are set aside while the
        /// cases run).</summary>
        private static void DTake(DX x)
        {
            LivingWorldComponent comp = x.comp;
            x.letters = new HashSet<Letter>(Find.LetterStack.LettersListForReading);
            x.archive = new HashSet<IArchivable>(Find.Archive.ArchivablesListForReading);
            x.messages = BLive().ToList();
            x.windows = new HashSet<Window>(Find.WindowStack.Windows);
            x.encounter = Interception.LastContext;
            x.figuresBefore = comp.figures.ToList();
            x.figureFields.Clear();
            foreach (Figure fig in x.figuresBefore) x.figureFields[fig] = HValueFields(fig);
            x.chronicle = comp.chronicle.Snapshot();
            x.objects.Clear();
            foreach (object o in new object[] { Tuning.T, x.tl, x.t2l }.Concat(comp.factionStates)) x.objects.Add((o, HValueFields(o)));
            x.grievances = x.fs.grievances.Select(g => (g, g.amount, g.reason)).ToList();
            x.relations = DRelations(x).Select(r => (r.baseGoodwill, r.kind)).ToArray();
            x.feudEnded = new Dictionary<int, int>(comp.feudEnded);
            x.hunters = Feuds.Hunters.ToList();
            x.deeds = comp.deeds.ToList();
            x.clock = SimClock.Save();
            x.figures = LivingWorldMod.Stored.figures;
            x.warDead = LivingWorldMod.Stored.warDead;
            x.hostages = LivingWorldMod.Stored.hostages;
            x.prepared = comp.preparedForRemoval;
            x.armed = WarDead.Armed;
            x.tFaction = x.t.Faction;
            x.leader = x.f.leader;
            x.recordsBefore = comp.prisoners.ToList();
            comp.prisoners.Clear();
            x.warDeadBefore = comp.warDead.ToList();
            comp.warDead.Clear();
            x.revengeBefore = comp.revenge.ToList();
            comp.revenge.Clear();
            x.queuedBefore = HQueue().Where(HTagged).ToList();
            HQueue().RemoveAll(HTagged);
        }

        /// <summary>The faction's stance towards the colony set directly (the maps' attack target caches are told, as <see cref="BStance"/>
        /// does).</summary>
        private static void DStance(Faction fac, int goodwill, bool hostile) => BStance(fac, goodwill, hostile);

        /// <summary>The fixture's own setting of the scene, again after every clean-up.</summary>
        private static void DSetup(DX x)
        {
            LivingWorldMod.Stored.figures = true;
            LivingWorldMod.Stored.warDead = true;
            LivingWorldMod.Stored.hostages = true;
            WarDead.Armed = true;
            x.comp.feudEnded.Clear(); // a town that ended a feud lately swears none: the cases need a sworn avenger
            DStance(x.f, -100, true);
        }

        private static void DClearMessages(DX x)
        {
            List<Message> live = BLive();
            live.RemoveAll(m => !x.messages.Contains(m));
            // Vanilla can evict older messages from the capped list while a check runs.
            live.InsertRange(0, x.messages.Where(m => !live.Contains(m)).ToList());
        }

        private static int DMessageCount(DX x) => BLive().Count(m => !x.messages.Contains(m));

        private static void DSafe(string id, System.Action step)
        {
            try
            {
                step();
            }
            catch (System.Exception e)
            {
                problems.Add($"{id}: clean-up threw {e.GetType().Name}: {e.Message}");
                Log.Message($"{DT}{id}: clean-up threw {e}");
            }
        }

        /// <summary>Everything a case made is gone and everything it changed is as it was (the records of <see cref="DX.kept"/>
        /// stay).</summary>
        private static void DClean(DX x, string id)
        {
            LivingWorldComponent comp = x.comp;
            DSafe(id, () =>
            {
                foreach (Letter l in Find.LetterStack.LettersListForReading.Where(l => !x.letters.Contains(l)).ToList()) Find.LetterStack.RemoveLetter(l);
                foreach (IArchivable a in Find.Archive.ArchivablesListForReading.Where(a => !x.archive.Contains(a)).ToList()) Find.Archive.Remove(a);
            });
            DSafe(id, () =>
            {
                foreach (Window w in Find.WindowStack.Windows.Where(w => !x.windows.Contains(w)).ToList())
                    Find.WindowStack.TryRemove(w, doCloseSound: false);
            });
            DSafe(id, () => comp.warDead.RemoveAll(r => !x.kept.Contains(r)));
            DSafe(id, () =>
            {
                foreach (Caravan c in x.caravans) RoadChecks.DisposeCaravan(c);
                x.caravans.Clear();
            });
            DSafe(id, () =>
            {
                comp.prisoners.Clear();
                foreach (Pawn p in x.pawns) HDropPawn(p);
                x.pawns.Clear();
            });
            DSafe(id, () =>
            {
                // A heir sworn by a kill is a new world pawn with a figure: it goes with the figure.
                foreach (Figure fig in comp.figures.Where(g => !x.figuresBefore.Contains(g)).ToList())
                    if (fig.pawn != null && !x.kept.Any(r => r.pawn == fig.pawn)) HDropPawn(fig.pawn);
                comp.figures.Clear();
                comp.figures.AddRange(x.figuresBefore);
                foreach (KeyValuePair<Figure, Dictionary<System.Reflection.FieldInfo, object>> kv in x.figureFields)
                    foreach (KeyValuePair<System.Reflection.FieldInfo, object> fv in kv.Value)
                        fv.Key.SetValue(kv.Key, fv.Value is List<int> l ? new List<int>(l) : fv.Value);
                Figures.ResetCache();
            });
            DSafe(id, () => HPurgeAllRevenge(comp));
            DSafe(id, () =>
            {
                if (x.t.Faction != x.tFaction) x.t.SetFaction(x.tFaction);
                x.f.defeated = false;
                FactionRelation[] relations = DRelations(x).ToArray();
                for (int i = 0; i < relations.Length; i++)
                {
                    relations[i].baseGoodwill = x.relations[i].baseGoodwill;
                    relations[i].kind = x.relations[i].kind;
                }
                foreach (Map m in Find.Maps) m.attackTargetsCache.Notify_FactionHostilityChanged(Faction.OfPlayer, x.f);
            });
            DSafe(id, () =>
            {
                foreach ((object target, Dictionary<System.Reflection.FieldInfo, object> fields) o in x.objects)
                    foreach (KeyValuePair<System.Reflection.FieldInfo, object> kv in o.fields) kv.Key.SetValue(o.target, kv.Value is List<int> l ? new List<int>(l) : kv.Value);
                x.fs.grievances.Clear();
                x.fs.grievances.AddRange(x.grievances.Select(g => g.g));
                foreach (var (g, amount, reason) in x.grievances)
                {
                    g.amount = amount;
                    g.reason = reason;
                }
                x.f.leader = x.leader;
            });
            DSafe(id, () =>
            {
                comp.feudEnded.Clear();
                foreach (KeyValuePair<int, int> kv in x.feudEnded) comp.feudEnded[kv.Key] = kv.Value;
                Feuds.Hunters.Clear();
                foreach (KeyValuePair<Pawn, Pawn> kv in x.hunters) Feuds.Hunters[kv.Key] = kv.Value;
                comp.deeds.Clear();
                comp.deeds.AddRange(x.deeds);
                comp.chronicle.Restore(x.chronicle);
            });
            DSafe(id, () =>
            {
                LivingWorldMod.Stored.figures = x.figures;
                LivingWorldMod.Stored.warDead = x.warDead;
                LivingWorldMod.Stored.hostages = x.hostages;
                comp.preparedForRemoval = x.prepared;
                SimClock.Restore(x.clock);
                WarDead.LastFeudRest = FeudRest.None;
                Interception.LastContext = x.encounter;
            });
            DSafe(id, () => DClearMessages(x));
        }

        /// <summary>The fixture's last step: the world's own records and vendettas are given back.</summary>
        private static void DRestoreWorld(DX x)
        {
            x.comp.prisoners.Clear();
            x.comp.prisoners.AddRange(x.recordsBefore);
            x.comp.warDead.Clear();
            x.comp.warDead.AddRange(x.warDeadBefore);
            x.comp.revenge.Clear();
            x.comp.revenge.AddRange(x.revengeBefore);
            HQueue().RemoveAll(HTagged);
            HQueue().AddRange(x.queuedBefore);
            WarDead.Armed = x.armed;
        }

        private static bool DCase(DX x, string id, System.Action body)
        {
            int before = problems.Count;
            Rand.PushState(0x57440000 + int.Parse(id.Substring(1)));
            try
            {
                DSetup(x);
                body();
            }
            catch (System.Exception e)
            {
                problems.Add($"{id}: threw {e.GetType().Name}: {e.Message}");
                Log.Message($"{DT}{id}: threw {e}");
            }
            finally
            {
                DClean(x, id);
                Rand.PopState();
            }
            return problems.Count == before;
        }

        private static void DCountedCase(DX x, string id, System.Action body)
        {
            if (DCase(x, id, body)) dCases++;
        }

        // ---- Pieces ----

        private static Pawn DFresh(DX x, Faction fac, float age = 40f)
        {
            PawnGenerationRequest request = age > 0f
                ? new PawnGenerationRequest(fac.RandomPawnKind(), fac, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true, canGeneratePawnRelations: false, fixedBiologicalAge: age, fixedChronologicalAge: age)
                : new PawnGenerationRequest(fac.RandomPawnKind(), fac, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true, canGeneratePawnRelations: false);
            Pawn p = PawnGenerator.GeneratePawn(request);
            x.pawns.Add(p);
            p.equipment?.DestroyAllEquipment();
            p.inventory?.DestroyAll();
            return p;
        }

        private static IntVec3 DCell(Map map) => CellFinder.TryFindRandomCellNear(map.Center, map, 12, c => c.Standable(map), out IntVec3 cell) ? cell : map.Center;

        private static Pawn DSpawn(DX x, Pawn p, Map map = null)
        {
            map ??= x.map;
            if (Find.WorldPawns.Contains(p)) Find.WorldPawns.RemovePawn(p);
            GenSpawn.Spawn(p, DCell(map), map);
            return p;
        }

        private static Pawn DColonist(DX x)
        {
            Pawn p = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true, canGeneratePawnRelations: false));
            GenSpawn.Spawn(p, DCell(x.map), x.map);
            x.pawns.Add(p);
            return p;
        }

        /// <summary>A figure as the world keeps one: a world pawn of the town's faction with a figure of the town, put on the colony's map
        /// (<paramref name="spawn"/>).</summary>
        private static Figure DW(DX x, FigureRole role = FigureRole.Warlord, float age = 40f, bool spawn = true, Settlement town = null)
        {
            town ??= x.t;
            Pawn p = DFresh(x, town.Faction, age);
            Find.WorldPawns.PassToWorld(p, PawnDiscardDecideMode.KeepForever);
            var fig = new Figure
            {
                id = x.comp.NextId(), pawn = p, role = role, status = FigureStatus.Active, factionId = town.Faction.loadID, homeId = town.ID, homeName = town.Label, name = p.Name.ToStringFull, sinceTicks = SimClock.Now,
            };
            x.comp.figures.Add(fig);
            Figures.ResetCache();
            if (spawn) DSpawn(x, p);
            return fig;
        }

        /// <summary>The figure is killed by a colonist (the vendettas of the world are cleared first: a kill needs room for one).</summary>
        private static void DKill(Figure w, Pawn by)
        {
            HPurgeAllRevenge(LivingWorldComponent.Instance);
            w.pawn.Kill(by == null ? (DamageInfo?)null : new DamageInfo(DamageDefOf.Cut, 999f, instigator: by));
        }

        private static Caravan DCar(DX x, PlanetTile tile)
        {
            Pawn colonist = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true, canGeneratePawnRelations: false));
            Caravan c = RoadChecks.MakeCaravan(tile, colonist);
            x.caravans.Add(c);
            return c;
        }

        /// <summary>The corpse leaves wherever it is and goes into the caravan's inventory.</summary>
        private static void DPut(Corpse c, Caravan car)
        {
            if (c.Spawned) c.DeSpawn();
            else c.holdingOwner?.Remove(c);
            CaravanInventoryUtility.GiveThing(car, c);
        }

        private static void DCarry(WarDeadRecord r, Caravan car) => DPut(WarDead.BodyOf(r), car);

        /// <summary>A figure killed by a colonist at home with its request made and its body in a caravan standing at <paramref
        /// name="at"/>.</summary>
        private static (Figure w, WarDeadRecord r, Caravan car) DCarried(DX x, Settlement at, FigureRole role = FigureRole.Warlord, float age = -1f)
        {
            Pawn colonist = DColonist(x);
            Figure w = DW(x, role, age);
            DKill(w, colonist);
            WarDeadRecord r = WarDead.For(w.pawn);
            if (r == null) throw new System.Exception("precondition: the kill made no request");
            Caravan car = DCar(x, at.Tile);
            DCarry(r, car);
            if (WarDead.CarriedBy(r) != car) throw new System.Exception("precondition: the body is not carried by the caravan");
            return (w, r, car);
        }

        private static List<Command_Action> DCommands(Caravan car, string name) =>
            car.GetGizmos().OfType<Command_Action>().Where(c => c.defaultLabel == "LW_WarDead_Label".Translate(name.Named("NAME")).Resolve()).ToList();

        private static Dialog_MessageBox DOpenConfirmation(Command_Action cmd)
        {
            var before = new HashSet<Window>(Find.WindowStack.Windows);
            cmd.action();
            return Find.WindowStack.Windows.OfType<Dialog_MessageBox>().Single(d => !before.Contains(d));
        }

        private static void DConfirm(Dialog_MessageBox d)
        {
            d.buttonAAction.Invoke();
            Find.WindowStack.TryRemove(d, doCloseSound: false);
        }

        private static void DConfirm(Command_Action cmd) => DConfirm(DOpenConfirmation(cmd));

        private static List<Letter> DNewLetters(DX x) => Find.LetterStack.LettersListForReading.Where(l => !x.letters.Contains(l)).ToList();

        private static List<Letter> DLetters(DX x, string label) => DNewLetters(x).Where(l => l.Label.Resolve() == label).ToList();

        private static string DPlain(TaggedString text) => text.Resolve().StripTags();

        private static string DText(Letter l) => l is ChoiceLetter choice ? DPlain(choice.Text) ?? "" : "";

        private static string DAskLabel(string name) => "LW_WarDeadAskLabel".Translate(name.Named("NAME")).Resolve();

        private static string DReturnedLabel(string name) => "LW_WarDeadReturnedLabel".Translate(name.Named("NAME")).Resolve();

        private static float DGrudge(DX x) => Diplomacy.GrudgeAgainst(x.fs, Faction.OfPlayer);

        private static void DQueueRevenge(DX x, Faction fac)
        {
            IncidentParms parms = StorytellerUtility.DefaultParmsNow(IncidentCategoryDefOf.ThreatBig, x.map);
            parms.faction = fac;
            parms.questTag = Revenge.QuestTag;
            Find.Storyteller.incidentQueue.Add(IncidentDefOf.RaidEnemy, DNow + 10, parms, retryDurationTicks: GenDate.TicksPerDay);
        }

        // ---- The cases ----

        private static void WarDeadChecks(LivingWorldComponent comp, Map map)
        {
            DX x;
            bool armed = WarDead.Armed;
            dCases = 0;
            deathCaseResults.Clear();
            d15LegibilityPassed = false;
            try
            {
                x = DFixture(comp, map);
                if (x == null)
                {
                    problems.Add("wardead: no faction with two spawned towns and another faction's town");
                    Log.Message($"{DT}cases={dCases}/16");
                    return;
                }
                Log.Message($"{DT}fixture: {x.f.Name} (F, {x.t.Label} T, {x.t2.Label} T2) and {x.u.Label} of {x.u.Faction.Name} (U)");
                int figuresBefore = comp.figures.Count;
                try
                {
                    DCountedCase(x, "d1", () => D1(x));
                    DCountedCase(x, "d2", () => D2(x));
                    DCountedCase(x, "d3", () => D3(x));
                    DCountedCase(x, "d4", () => D4(x));
                    DCountedCase(x, "d5", () => D5(x));
                    DCountedCase(x, "d6", () => D6(x));
                    DCountedCase(x, "d7", () => D7(x));
                    DCountedCase(x, "d8", () => D8(x));
                    DCountedCase(x, "d9", () => D9(x));
                    DCountedCase(x, "d10", () => D10(x));
                    DCountedCase(x, "d11", () => D11(x));
                    DCountedCase(x, "d12", () => D12(x));
                    DCountedCase(x, "d13", () => D13(x));
                    DCountedCase(x, "d14", () => D14(x));
                    d15LegibilityPassed = DCase(x, "d15", () => D15(x));
                    DeathCase(x, "d17", () => DeathNestedCredit(x));
                    DeathCase(x, "d18", () => DeathResurrection(x));
                    DeathCase(x, "d19", () => DeathCaptivityAndPublication(x));
                    DeathCase(x, "d20", () => DeathPatchRegistration(x));
                    DeathCase(x, "d21", () => DeathUnwind(x));
                    DeathCase(x, "d22", () => DeathBodyReplacedDuringObservation(x));
                    DeathCase(x, "d23", () => DeathPrefixReentry(x));
                    DeathCase(x, "d24", () => DeathEligibility(x));
                    DeathCase(x, "d26", () => DeathPublicationReentry(x));
                }
                finally
                {
                    DClean(x, "wardead");
                    DSafe("wardead", () => DRestoreWorld(x));
                }
                DExpect("wardead", comp.figures.Count == figuresBefore, $"figures {figuresBefore} -> {comp.figures.Count}");
                DExpect("wardead", comp.warDead.Count == x.warDeadBefore.Count, $"{comp.warDead.Count} requests left");
                Log.Message($"{DT}cases={dCases}/16 (removal and reload checks pending)");
            }
            finally
            {
                WarDead.Armed = armed;
            }
        }

        /// <summary>A request at the death.</summary>
        private static void D1(DX x)
        {
            Pawn colonist = DColonist(x);
            Figure w = DW(x);
            int recorded = WarDead.StatRecorded, now = DNow;
            DKill(w, colonist);
            WarDeadRecord r = WarDead.For(w.pawn);
            DExpect("d1", r != null, "no request after the kill");
            DExpect("d1", WarDead.StatRecorded == recorded + 1, $"StatRecorded {recorded} -> {WarDead.StatRecorded}");
            if (r == null) return;
            PendingRevenge pr = x.comp.revenge.FirstOrDefault(p => p.factionId == x.f.loadID && p.figureId < 0 && p.lw_rescuePawn < 0);
            DExpect("d1", r.pawn == w.pawn && r.figureId == w.id && r.factionId == x.f.loadID && r.homeId == x.t.ID, $"identity: pawn {r.pawn == w.pawn}, figure {r.figureId}/{w.id}, faction {r.factionId}, home {r.homeId}");
            DExpect("d1", r.name == w.name && r.roleLabel == w.RoleLabel && r.homeName == x.t.Label && r.factionName == x.f.Name, $"snapshots {r.name}/{r.roleLabel}/{r.homeName}/{r.factionName}");
            DExpect("d1", r.diedTick == now && r.deadlineTick == now + Tuning.T.warDeadDays * GenDate.TicksPerDay, $"times: died {r.diedTick}/{now}, deadline {r.deadlineTick}");
            DExpect("d1", r.byColony && r.eases && !r.captive && !r.asked, $"flags: byColony {r.byColony}, eases {r.eases}, captive {r.captive}, asked {r.asked}");
            DExpect("d1", pr != null && r.vendettaCause >= 0 && r.vendettaCause == pr.causeId, $"vendetta cause {r.vendettaCause}, the new vendetta's {pr?.causeId}");
            DExpect("d1", WarDead.BodyOf(r) != null && WarDead.BodyOf(r) == w.pawn.Corpse, "the body is not the pawn's corpse");
            DExpect("d1", DLetters(x, DAskLabel(w.name)).Count == 0, "a request letter before the daily check");
            ReplayDeath(w.pawn);
            DExpect("d1", WarDead.For(w.pawn) == r && WarDead.StatRecorded == recorded + 1, "the same death was recorded twice");

            Figure fallen = DW(x, FigureRole.Warlord, 50f);
            while (x.comp.figures.Count < Figures.MaxFigures)
                x.comp.figures.Add(new Figure { id = x.comp.NextId(), status = FigureStatus.Active, visits = 100 });
            DKill(fallen, colonist);
            DExpect("d1", x.comp.figures.Any(a => a.FeudOpen && a.avenges == fallen.name), "precondition: the capped roster did not register an avenger");
            DExpect("d1", WarDead.For(fallen.pawn)?.figureId == fallen.id, "the capped roster lost the fallen figure's request");
            PendingRevenge older = x.comp.revenge.Single(v => v.factionId == x.f.loadID && v.figureId < 0);
            Figure withOldDeed = DW(x, FigureRole.Traveller);
            withOldDeed.deeds.Add(older.causeId);
            withOldDeed.pawn.Kill(null);
            DExpect("d1", WarDead.For(withOldDeed.pawn)?.vendettaCause == -1, "the request claimed an older vendetta from the figure's deeds");
        }

        /// <summary>Who qualifies.</summary>
        private static void D2(DX x)
        {
            LivingWorldComponent comp = x.comp;
            ReplayDeath(null);
            Pawn colonist = DColonist(x);
            // A plain raider of F is no figure.
            Pawn raider = DSpawn(x, DFresh(x, x.f));
            raider.Kill(new DamageInfo(DamageDefOf.Cut, 999f, instigator: colonist));
            DExpect("d2", comp.warDead.Count == 0, "a request for a plain raider");
            // A figure killed unspawned leaves no body.
            Figure far = DW(x, FigureRole.Traveller, spawn: false);
            far.pawn.Kill(new DamageInfo(DamageDefOf.Cut, 999f, instigator: colonist));
            DExpect("d2", far.pawn.Corpse == null && far.status == FigureStatus.Dead && comp.warDead.Count == 0, $"bodyless death: figure {far.status}, corpse {far.pawn.Corpse != null}, requests {comp.warDead.Count}");
            DExpect("d2", WarDead.OnOwnGround(x.t, x.f.loadID) && !WarDead.OnOwnGround(x.map.Parent, x.f.loadID) && !WarDead.OnOwnGround(x.t, x.u.Faction.loadID) && !WarDead.OnOwnGround(null, x.f.loadID),
                $"OnOwnGround: T {WarDead.OnOwnGround(x.t, x.f.loadID)}, the colony {WarDead.OnOwnGround(x.map.Parent, x.f.loadID)}");
            // The part off, history, a full list, a figure who joined, not armed.
            LivingWorldMod.Stored.warDead = false;
            DKill(DW(x, FigureRole.Traveller), colonist);
            DExpect("d2", comp.warDead.Count == 0, "a request with the setting off");
            LivingWorldMod.Stored.warDead = true;
            LivingWorldMod.Stored.figures = false;
            Figure noFigures = DW(x, FigureRole.Traveller);
            DKill(noFigures, colonist);
            DExpect("d2", comp.warDead.Count == 0, "a request with notable people off");
            LivingWorldMod.Stored.figures = true;
            using (SimClock.History(-1))
                DKill(DW(x, FigureRole.Traveller), colonist);
            DExpect("d2", comp.warDead.Count == 0, "a request in history");
            for (int i = 0; i < Tuning.T.warDeadMaxOpen; i++) comp.warDead.Add(new WarDeadRecord { id = comp.NextId(), factionId = x.f.loadID, homeId = x.t.ID });
            DKill(DW(x, FigureRole.Traveller), colonist);
            DExpect("d2", comp.warDead.Count == Tuning.T.warDeadMaxOpen, $"{comp.warDead.Count} open requests with {Tuning.T.warDeadMaxOpen} the most");
            comp.warDead.Clear();
            Figure joined = DW(x, FigureRole.Traveller);
            joined.status = FigureStatus.Joined;
            DKill(joined, colonist);
            DExpect("d2", comp.warDead.Count == 0, "a request for a figure who joined the colony");
            comp.warDead.Clear();
            WarDead.Armed = false;
            DKill(DW(x, FigureRole.Traveller), colonist);
            WarDead.Armed = true;
            DExpect("d2", comp.warDead.Count == 0, "a request outside the checks (not armed)");
            // Whose doing it was.
            Figure unspawned = DW(x, FigureRole.Traveller, spawn: false);
            Pawn enemy = DFresh(x, x.f);
            DExpect("d2", !WarDead.ByColony(unspawned, unspawned.pawn, null), "by the colony: an unspawned figure, no blow");
            DExpect("d2", !WarDead.ByColony(unspawned, unspawned.pawn, new DamageInfo(DamageDefOf.Cut, 5f, instigator: enemy)), "by the colony: a blow of another faction's pawn");
            DExpect("d2", WarDead.ByColony(unspawned, unspawned.pawn, new DamageInfo(DamageDefOf.Cut, 5f, instigator: colonist)), "not by the colony: a colonist's blow");
            unspawned.downedBy = colonist;
            DExpect("d2", WarDead.ByColony(unspawned, unspawned.pawn, null), "not by the colony: downed by a colonist");
            unspawned.downedBy = null;
            unspawned.status = FigureStatus.Captured;
            DExpect("d2", WarDead.ByColony(unspawned, unspawned.pawn, null), "not by the colony: a captive's death");
            Figure home = DW(x, FigureRole.Traveller);
            DExpect("d2", WarDead.ByColony(home, home.pawn, null), "not by the colony: died on the colony's map");
            // A captive figure dying in the cells.
            Figure captive = DW(x, FigureRole.Warlord);
            captive.pawn.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Prisoner);
            DExpect("d2", captive.status == FigureStatus.Captured, $"precondition: the captive figure is {captive.status}");
            captive.pawn.Kill(null);
            WarDeadRecord r = WarDead.For(captive.pawn);
            DExpect("d2", r != null && r.captive && r.byColony && r.eases, $"the captive figure's request: {(r == null ? "none" : $"captive {r.captive}, byColony {r.byColony}, eases {r.eases}")}");
            DOffHomeDeaths(x);
        }

        private static Map DGenerateMap(MapParent parent)
        {
            // The real map and spawn/kill paths, with plain terrain and no generated inhabitants.
            var generator = new MapGeneratorDef { genSteps = new List<GenStepDef>() };
            Map map = MapGenerator.GenerateMap(new IntVec3(80, 1, 80), parent, generator, extraInitBeforeContentGen: m =>
            {
                foreach (IntVec3 cell in m.AllCells) m.terrainGrid.SetTerrain(cell, TerrainDefOf.Soil);
            });
            LongEventDrain.Drain("warddead"); // the burst has no frames; pump what the map queued
            return map;
        }

        private static void DOffHomeDeaths(DX x)
        {
            bool removeOwn = !x.t.HasMap;
            Map own = x.t.Map ?? DGenerateMap(x.t);
            try
            {
                Figure w = DW(x, FigureRole.Traveller, spawn: false);
                DSpawn(x, w.pawn, own);
                DKill(w, null);
                DExpect("d2", w.pawn.Corpse?.MapHeld?.Parent == x.t, "precondition: the own-ground corpse is outside the settlement map");
                DExpect("d2", WarDead.For(w.pawn) == null, "a request for a figure killed on their own ground");
                HDropPawn(w.pawn);
            }
            finally
            {
                if (removeOwn) Current.Game.DeinitAndRemoveMap(own, notifyPlayer: false);
            }

            var nearby = new List<PlanetTile>();
            x.t.Tile.Layer.GetTileNeighbors(x.t.Tile, nearby);
            PlanetTile tile = nearby.FirstOrDefault(t => !Find.World.Impassable(t) && !Find.WorldObjects.AnyWorldObjectAt(t), PlanetTile.Invalid);
            if (!tile.Valid) throw new System.Exception("precondition: no free encounter tile near T");
            var encounter = (MapParent)WorldObjectMaker.MakeWorldObject(WorldObjectDefOf.Ambush);
            encounter.Tile = tile;
            Find.WorldObjects.Add(encounter);
            Map map = null;
            Faction thirdFaction = x.u.Faction;
            FactionRelation withColony = thirdFaction.RelationWith(Faction.OfPlayer);
            FactionRelation withVictim = thirdFaction.RelationWith(x.f);
            FactionRelationKind colonyKind = withColony.kind, victimKind = withVictim.kind;
            try
            {
                map = DGenerateMap(encounter);
                DExpect("d2", !map.IsPlayerHome, "precondition: the encounter is a home map");
                Pawn witness = DSpawn(x, DFresh(x, Faction.OfPlayer), map);
                Figure delayed = DW(x, spawn: false);
                DSpawn(x, delayed.pawn, map);
                int goodwill = x.f.BaseGoodwillWith(Faction.OfPlayer);
                Pawn victim = delayed.pawn;
                var wound = new DamageInfo(DamageDefOf.Cut, 5f, armorPenetration: 100f, instigator: witness, hitPart: victim.RaceProps.body.corePart);
                DExpect("d2", victim.TakeDamage(wound).totalDamageDealt > 0 && !victim.Downed && !victim.Dead, "precondition: the colonial wound was absent or immediately downed the figure");
                Diplomacy.AddGrudge(x.fs, Faction.OfPlayer, 20f, "older grievance");
                float grudge = DGrudge(x);
                // A null damage event models delayed death where the original blow did not down the pawn.
                DKill(delayed, null);
                DExpect("d2", DGrudge(x) == grudge, "precondition: the delayed death itself added a grievance");
                DOffHomeReturn(x, delayed, colony: true);
                DExpect("d2", x.f.BaseGoodwillWith(Faction.OfPlayer) == goodwill && DGrudge(x) == grudge, "the encounter return rewarded a colony death or eased an older grievance");

                withColony.kind = FactionRelationKind.Neutral;
                withVictim.kind = FactionRelationKind.Hostile;
                Pawn killer = DSpawn(x, DFresh(x, thirdFaction), map);
                Figure thirdParty = DW(x, FigureRole.Traveller, spawn: false);
                DSpawn(x, thirdParty.pawn, map);
                DExpect("d2", witness.Spawned && witness.Map == map && !witness.IsPrisoner && !killer.Faction.HostileTo(Faction.OfPlayer)
                    && killer.Faction.HostileTo(thirdParty.pawn.Faction), "precondition: no colony witness or independent attacker hostile to the victim");
                DKill(thirdParty, killer);
                int delta = x.f.CalculateAdjustedGoodwillChange(Faction.OfPlayer, Tuning.T.warDeadGoodwill);
                DOffHomeReturn(x, thirdParty, colony: false);
                DExpect("d2", delta > 0 && x.f.BaseGoodwillWith(Faction.OfPlayer) == goodwill + delta
                    && System.Math.Abs(DGrudge(x) - (grudge - Tuning.T.warDeadGrudgeRelief)) < 0.01f,
                    "the third-party return did not grant adjusted goodwill and relief");

                if (ModsConfig.RoyaltyActive)
                {
                    // Keep the same faction relations to model a visitor who remains neutral after the psycast.
                    AbilityDef berserk = DefDatabase<AbilityDef>.GetNamed("Berserk");
                    CompAbilityEffect_GiveMentalState.TryGiveMentalState(MentalStateDefOf.Berserk, killer, berserk, StatDefOf.PsychicSensitivity, witness);
                    Figure provoked = DW(x, FigureRole.Traveller, spawn: false);
                    DSpawn(x, provoked.pawn, map);
                    DExpect("d2", killer.MentalStateDef == MentalStateDefOf.Berserk && killer.MentalState?.sourceFaction == Faction.OfPlayer
                        && !killer.Faction.HostileTo(Faction.OfPlayer) && killer.Faction.HostileTo(provoked.pawn.Faction),
                        "precondition: the visitor was not berserk from a colony psycast or had unexpected faction relations");
                    goodwill = x.f.BaseGoodwillWith(Faction.OfPlayer);
                    grudge = DGrudge(x);
                    DKill(provoked, killer);
                    DOffHomeReturn(x, provoked, colony: true);
                    DExpect("d2", x.f.BaseGoodwillWith(Faction.OfPlayer) == goodwill && DGrudge(x) == grudge,
                        "the berserk visitor's kill granted goodwill or grudge relief");
                }
                HDropPawn(killer);
                HDropPawn(witness);

                Figure stranded = DW(x, FigureRole.Traveller, spawn: false);
                DSpawn(x, stranded.pawn, map);
                DKill(stranded, null);
                WarDeadRecord lost = WarDead.For(stranded.pawn) ?? throw new System.Exception("precondition: the map-close kill made no request");
                Current.Game.DeinitAndRemoveMap(map, notifyPlayer: false);
                map = null;
                DExpect("d2", WarDead.Validate(lost) == WarDeadEnd.Lost, "the request still has a body after its temporary map closed");
            }
            finally
            {
                withColony.kind = colonyKind;
                withVictim.kind = victimKind;
                if (map != null) Current.Game.DeinitAndRemoveMap(map, notifyPlayer: false);
                if (!encounter.Destroyed) encounter.Destroy();
            }
        }

        private static void DOffHomeReturn(DX x, Figure w, bool colony)
        {
            WarDeadRecord r = WarDead.For(w.pawn) ?? throw new System.Exception("precondition: the off-home kill made no request");
            DExpect("d2", r.byColony == colony && r.eases != colony, $"off-home death: colony {r.byColony}, eases {r.eases}, expected colony {colony}");
            Caravan car = DCar(x, x.t.Tile);
            Corpse body = WarDead.BodyOf(r);
            DCarry(r, car);
            Command_Action command = DCommands(car, w.name).Single(c => !c.Disabled);
            DConfirm(command);
            DExpect("d2", body.Destroyed && !x.comp.warDead.Contains(r), "the off-home handover did not consume its corpse and request");
        }

        /// <summary>The ask, once.</summary>
        private static void D3(DX x)
        {
            Pawn colonist = DColonist(x);
            Figure w = DW(x, FigureRole.Warlord, 50f);
            DKill(w, colonist);
            WarDeadRecord r = WarDead.For(w.pawn);
            Figure avenger = x.comp.figures.FirstOrDefault(a => a.FeudOpen && a.avenges == w.name);
            DExpect("d3", r != null && avenger != null, $"precondition: request {r != null}, a sworn avenger {avenger != null}");
            if (r == null || avenger == null) return;
            int asked = WarDead.StatAsked;
            WarDead.DailyCheck(x.comp);
            List<Letter> letters = DLetters(x, DAskLabel(w.name));
            DExpect("d3", letters.Count == 1 && letters[0].def == LetterDefOf.NeutralEvent, $"{letters.Count} request letters");
            if (letters.Count == 1)
            {
                string text = DText(letters[0]);
                Log.Message($"{DT}d3 letter: '{letters[0].Label.Resolve()}' / {text.Replace("\n", " | ")}");
                DExpect("d3", text.Contains(r.homeName.StripTags()) && text.Contains(r.name.StripTags()), $"the letter does not name the town and the dead: {text}");
                DExpect("d3", text.Contains(DPlain("LW_WarDeadAskTruce".Translate(r.homeName.Named("HOME"))).Trim()), "no truce clause for a hostile faction");
                DExpect("d3", text.Contains(DPlain("LW_WarDeadAskFeud".Translate(avenger.name.Named("AVENGER"), r.name.Named("NAME"))).Trim()), "no feud clause for a sworn avenger");
                DExpect("d3", letters[0].lookTargets?.PrimaryTarget.Thing == WarDead.BodyOf(r), "the ask does not point to the corpse");
                string deadline = (Tuning.T.warDeadDays * GenDate.TicksPerDay).ToStringTicksToPeriod(allowSeconds: false, allowYears: false);
                string expectedAsk = DPlain("LW_WarDeadAskText".Translate(x.f.Name.Named("FACTION"), r.homeName.Named("HOME"), r.name.Named("NAME"),
                    r.roleLabel.Named("ROLE"), deadline.Named("DAYS")).CapitalizeFirst());
                DExpect("d3", expectedAsk.Contains(deadline) && text.Contains(expectedAsk), $"the ask has no deadline in days: {text}");
            }
            DExpect("d3", r.asked && WarDead.StatAsked == asked + 1, $"asked {r.asked}, StatAsked {asked} -> {WarDead.StatAsked}");
            WarDead.DailyCheck(x.comp);
            DExpect("d3", DLetters(x, DAskLabel(w.name)).Count == 1 && WarDead.StatAsked == asked + 1, $"asked again: {DLetters(x, DAskLabel(w.name)).Count} letters, StatAsked {WarDead.StatAsked}");
            DStance(x.f, 0, false);
            Figure peaceful = DW(x, FigureRole.Traveller);
            DKill(peaceful, null);
            WarDead.DailyCheck(x.comp);
            DExpect("d3", !DText(DLetters(x, DAskLabel(peaceful.name)).Single()).Contains(DPlain("LW_WarDeadAskTruce".Translate(x.t.Label.Named("HOME"))).Trim()),
                "a truce clause for a faction at peace");
        }

        /// <summary>The command at a town.</summary>
        private static void D4(DX x)
        {
            Pawn colonist = DColonist(x);
            Figure w = DW(x, FigureRole.Traveller);
            DKill(w, colonist);
            WarDeadRecord r = WarDead.For(w.pawn);
            if (r == null) throw new System.Exception("precondition: the kill made no request");
            Caravan car = DCar(x, x.t.Tile);
            DExpect("d4", DCommands(car, w.name).Count == 0, "a command at T for a caravan without the body");
            DCarry(r, car);
            List<Command_Action> at = DCommands(car, w.name);
            DExpect("d4", at.Count == 1 && !at[0].Disabled, $"{at.Count} commands at T for the carried body (disabled {(at.Count == 1 ? at[0].Disabled.ToString() : "-")})");
            // Another faction's town.
            Caravan carU = DCar(x, x.u.Tile);
            DCarry(r, carU);
            DExpect("d4", DCommands(carU, w.name).Count == 0, "a command at U (another faction's town)");
            // F's other town while the home stands.
            Caravan car2 = DCar(x, x.t2.Tile);
            DCarry(r, car2);
            List<Command_Action> other = DCommands(car2, w.name);
            string notHere = "LW_WarDead_NotHere".Translate(w.name.Named("NAME"), x.t.Label.Named("HOME")).Resolve();
            DExpect("d4", other.Count == 1 && other[0].Disabled && other[0].disabledReason == notHere, $"at T2 while T stands: {other.Count} commands, {(other.Count == 1 ? $"disabled {other[0].Disabled} '{other[0].disabledReason}'" : "")}");

            string deadline = (Tuning.T.warDeadDays * GenDate.TicksPerDay).ToStringTicksToPeriod(allowSeconds: false, allowYears: false);
            string AskText(Figure figure, string town) => DPlain(("LW_WarDeadAskText".Translate(x.f.Name.Named("FACTION"), town.Named("HOME"),
                figure.name.Named("NAME"), figure.RoleLabel.Named("ROLE"), deadline.Named("DAYS")) +
                "LW_WarDeadAskTruce".Translate(town.Named("HOME"))).CapitalizeFirst());

            WarDead.DailyCheck(x.comp);
            Letter originalAsk = DLetters(x, DAskLabel(w.name)).Single();
            string originalText = DText(originalAsk);
            DExpect("d4", originalText.StartsWith(AskText(w, x.t.Label), System.StringComparison.Ordinal), $"the original ask does not direct the caravan to T: {originalText}");
            Figure fresh = DW(x, FigureRole.Traveller);
            DKill(fresh, colonist);

            // The home changed hands: F's other town takes the body.
            x.t.SetFaction(x.u.Faction);
            DCarry(r, car);
            DExpect("d4", DCommands(car, w.name).Count == 0, "a command at T once it is another faction's");
            DExpect("d4", WarDead.TownLine(x.tl) == null, "the new owners still ask for the body");
            WarDead.DailyCheck(x.comp);
            DExpect("d4", DLetters(x, DAskLabel(w.name)).Single() == originalAsk && DText(originalAsk) == originalText,
                "the original ask changed after T changed hands");

            // A new ask keeps the traveller's recorded origin and directs the caravan to a current town of F.
            List<string> towns = Find.WorldObjects.Settlements.Where(town => town.Spawned && town.Faction == x.f).Select(town => town.Label).ToList();
            string ask = DText(DLetters(x, DAskLabel(fresh.name)).Single());
            DExpect("d4", towns.Any(town => ask.StartsWith(AskText(fresh, town), System.StringComparison.Ordinal)), $"the new ask has incorrect directions or traveller origin: {ask}");
            string matter = OpenMatters.Build(DNow).Single(m => m.kind == MatterKind.WarDead && m.sortId == r.id).what;
            string carried = "LW_Matter_WarDeadCarried".Translate(car.LabelCap.Named("CARAVAN")).Resolve();
            DExpect("d4", towns.Any(town => matter == "LW_Matter_WarDead".Translate(w.name.Named("NAME"), town.Named("HOME")).Resolve() + carried),
                $"the Region matter does not name an eligible town: {matter}");
            string corpseLine = WarDead.CorpseLine(WarDead.BodyOf(r));
            DExpect("d4", towns.Any(town => corpseLine == "LW_WarDead_CorpseLine".Translate(deadline, x.f.Name.Named("FACTION"), town.Named("HOME")).Resolve()),
                $"the corpse line does not name an eligible town: {corpseLine}");
            string truce = "LW_WarDead_Truce".Translate(w.name.Named("NAME"), x.t2.Label.Named("HOME")).Resolve();
            var option = x.t2.GetFloatMenuOptions(car).SingleOrDefault(o => o.Label == truce);
            DExpect("d4", option != null, "the fallback truce option does not name T2");
            if (option != null)
            {
                option.action();
                DExpect("d4", car.pather.Moving && car.pather.Destination == x.t2.Tile, "the fallback option did not route to T2");
                car.pather.StopDead();
            }
            DCarry(r, car2);
            List<Command_Action> fallback = DCommands(car2, w.name);
            DExpect("d4", fallback.Count == 1 && !fallback[0].Disabled, $"at T2 with T lost: {fallback.Count} commands, disabled {(fallback.Count == 1 ? fallback[0].Disabled.ToString() : "-")}");
            if (fallback.Count == 1)
            {
                string description = "LW_WarDead_Desc".Translate(w.name.Named("NAME"), w.RoleLabel.Named("ROLE"), x.t2.Label.Named("HOME"), x.f.Name.Named("FACTION")).Resolve();
                DExpect("d4", fallback[0].defaultDesc == description, "the fallback command does not describe the handover at T2");
                Dialog_MessageBox dialog = DOpenConfirmation(fallback[0]);
                string confirmation = "LW_WarDead_Confirm".Translate(w.name.Named("NAME"), x.t2.Label.Named("HOME")).Resolve();
                DExpect("d4", dialog.text.Resolve() == confirmation, "the fallback confirmation does not name T2");
                Find.WindowStack.TryRemove(dialog, doCloseSound: false);
            }
            x.t.SetFaction(x.tFaction);
            // The caravan is on the road.
            DCarry(r, car);
            DExpect("d4", car.pather.StartPath(x.t2.Tile, null, repathImmediately: true) && car.pather.Moving, "precondition: the caravan did not start moving");
            List<Command_Action> moving = DCommands(car, w.name);
            string stop = "LW_WarDead_Moving".Translate(x.t.Label.Named("HOME")).Resolve();
            DExpect("d4", moving.Count == 1 && moving[0].Disabled && moving[0].disabledReason == stop, $"a moving caravan: {moving.Count} commands, {(moving.Count == 1 ? $"disabled {moving[0].Disabled} '{moving[0].disabledReason}'" : "")}");
            car.pather.StopDead();
        }

        /// <summary>The return.</summary>
        private static void D5(DX x)
        {
            LivingWorldComponent comp = x.comp;
            x.tl.fame = 0f;
            (Figure w, WarDeadRecord r, Caravan car) = DCarried(x, x.t, FigureRole.Warlord);
            Corpse body = WarDead.BodyOf(r);
            Pawn owner = CaravanInventoryUtility.GetOwnerOf(car, body);
            float grudge = DGrudge(x);
            int goodwill = x.f.BaseGoodwillWith(Faction.OfPlayer), returned = HChronicle(comp, "LW_WarDeadReturned"), deeds = w.deeds.Count, legends = comp.deeds.Count(d => d.pawn == owner), returns = WarDead.StatReturned;
            var reasons = x.fs.grievances.Where(g => g.otherFactionId == Faction.OfPlayer.loadID).Select(g => g.reason).ToList();
            DExpect("d5", grudge >= 25f && r.byColony && owner != null, $"precondition: grudge {grudge}, byColony {r.byColony}, owner {owner != null}");
            List<Command_Action> commands = DCommands(car, w.name);
            DExpect("d5", commands.Count == 1 && !commands[0].Disabled, $"{commands.Count} commands");
            if (commands.Count != 1) return;
            Dialog_MessageBox stale = DOpenConfirmation(commands[0]);
            Caravan spare = DCar(x, x.t.Tile);
            DPut(body, spare);
            DConfirm(stale);
            string notCarried = "LW_WarDead_NotCarried".Translate().Resolve();
            DExpect("d5", !body.Destroyed && comp.warDead.Contains(r) && BMsg(notCarried) == 1, "the stale confirmation did not refuse missing cargo distinctly");
            DPut(body, car);
            DConfirm(commands[0]);
            DExpect("d5", body.Destroyed && CaravanInventoryUtility.GetOwnerOf(car, body) == null, $"the body: destroyed {body.Destroyed}");
            DExpect("d5", WarDead.For(w.pawn) == null && !comp.warDead.Contains(r) && WarDead.StatReturned == returns + 1, $"the request: left {comp.warDead.Contains(r)}, StatReturned {returns} -> {WarDead.StatReturned}");
            DExpect("d5", x.f.BaseGoodwillWith(Faction.OfPlayer) == goodwill, $"goodwill for the colony's own kill {goodwill} -> {x.f.BaseGoodwillWith(Faction.OfPlayer)}");
            DExpect("d5", System.Math.Abs(DGrudge(x) - (grudge - Tuning.T.warDeadGrudgeRelief)) < 0.01f, $"grudge {grudge} -> {DGrudge(x)}");
            DExpect("d5", x.fs.grievances.Where(g => g.otherFactionId == Faction.OfPlayer.loadID).Select(g => g.reason).SequenceEqual(reasons), "the grievance's reason changed");
            DExpect("d5", System.Math.Abs(x.tl.fame - Tuning.T.warDeadFame) < 0.001f, $"T's fame {x.tl.fame}");
            DExpect("d5", HChronicle(comp, "LW_WarDeadReturned") == returned + 1, "the chronicle entry");
            DExpect("d5", w.deeds.Count == deeds + 1, $"the figure's deeds {deeds} -> {w.deeds.Count}");
            DExpect("d5", comp.deeds.Count(d => d.pawn == owner) == legends + 1, "the carrier's deed");
            List<Letter> letters = DLetters(x, DReturnedLabel(w.name));
            DExpect("d5", letters.Count == 1 && letters[0].def == LetterDefOf.PositiveEvent, $"{letters.Count} letters for the return");
            DExpect("d5", w.status == FigureStatus.Dead && comp.chronicle.Get(w.deeds[0]) != null, $"the figure: {w.status}");
            int chronicle = comp.chronicle.Count;
            float after = DGrudge(x);
            DExpect("d5", !WarDead.Return(r.id, car, x.t) && comp.chronicle.Count == chronicle && System.Math.Abs(DGrudge(x) - after) < 0.01f && x.f.BaseGoodwillWith(Faction.OfPlayer) == goodwill, "a second return did something");
            // A pruned figure: still returns from its snapshots, without a deed.
            (Figure w3, WarDeadRecord r3, Caravan car3) = DCarried(x, x.t, FigureRole.Traveller);
            x.comp.figures.Remove(w3);
            Figures.ResetCache();
            int entries = HChronicle(comp, "LW_WarDeadReturned"), kept = w3.deeds.Count;
            DExpect("d5", WarDead.Return(r3.id, car3, x.t) && HChronicle(comp, "LW_WarDeadReturned") == entries + 1 && w3.deeds.Count == kept, "a pruned figure's body was not returned from the snapshots, or got a deed");
            DReturnFaults(x);
        }

        private const string DFailure = "war dead fixture callback failure";
        private static Corpse dFaultBody;
        private static Figure dRecoveryFaultFigure;
        private static bool dRecoveryFaultFired, dGoodwillFaultFired;
        private static Faction dFaultFaction;
        private enum DestroyFault { Throw, DetachThenThrow, Suppress }
        private static DestroyFault dDestroyFault;

        private static bool DDestroyPrefix(Corpse __instance)
        {
            if (__instance != dFaultBody) return true;
            if (dDestroyFault == DestroyFault.Suppress) return false;
            if (dDestroyFault == DestroyFault.DetachThenThrow)
            {
                __instance.InnerPawn = null;
                __instance.holdingOwner.Remove(__instance);
            }
            throw new System.InvalidOperationException(DFailure);
        }

        private static void DGoodwillPrefix(Faction __instance)
        {
            if (__instance != dFaultFaction) return;
            dGoodwillFaultFired = true;
            throw new System.InvalidOperationException(DFailure);
        }

        private static void DInventoryAddedPostfix(ThingOwner __instance, Thing item)
        {
            if (dRecoveryFaultFigure == null || item != dFaultBody || item.holdingOwner != __instance || __instance.IndexOf(item) < 0) return;
            dRecoveryFaultFired = true;
            WarDead.Notify_Died(dRecoveryFaultFigure.pawn, dRecoveryFaultFigure.pawn.Corpse, null, dRecoveryFaultFigure, deathGrudge: false, vendettaCause: -1);
            throw new System.InvalidOperationException(DFailure);
        }

        private static bool DExpectedErrorPrefix(string text) => !text.StartsWith("[LivingWorld] war dead ") || !text.Contains(DFailure);

        private static void DReturnFaults(DX x)
        {
            (Figure w, WarDeadRecord r, Caravan car) = DCarried(x, x.t, FigureRole.Warlord);
            Corpse body = WarDead.BodyOf(r);
            Pawn owner = CaravanInventoryUtility.GetOwnerOf(car, body);
            int returned = WarDead.StatReturned;
            int entries = HChronicle(x.comp, "LW_WarDeadReturned");
            PendingRevenge vendetta = x.comp.revenge.Single(p => p.causeId == r.vendettaCause && p.factionId == r.factionId);
            var harmony = new Harmony(LivingWorldStartup.HarmonyId + ".wardeadrig");
            try
            {
                void Patch(System.Type type, string target, string prefix) => harmony.Patch(AccessTools.Method(type, target),
                    prefix: new HarmonyMethod(AccessTools.Method(typeof(PrisonerChecks), prefix)));
                Patch(typeof(Log), nameof(Log.ErrorOnce), nameof(DExpectedErrorPrefix));
                Patch(typeof(Corpse), nameof(Corpse.Destroy), nameof(DDestroyPrefix));
                Patch(typeof(Faction), nameof(Faction.TryAffectGoodwillWith), nameof(DGoodwillPrefix));
                harmony.Patch(AccessTools.DeclaredMethod(typeof(ThingOwner), "NotifyAdded"),
                    postfix: new HarmonyMethod(AccessTools.Method(typeof(PrisonerChecks), nameof(DInventoryAddedPostfix))));
                dFaultBody = body;
                foreach (DestroyFault fault in new[] { DestroyFault.Throw, DestroyFault.DetachThenThrow, DestroyFault.Suppress })
                {
                    dDestroyFault = fault;
                    bool success = WarDead.Return(r.id, car, x.t);
                    DExpect("d5", !success && x.comp.warDead.Contains(r) && WarDead.BodyOf(r) == body && CaravanInventoryUtility.GetOwnerOf(car, body) == owner
                        && WarDead.StatReturned == returned && HChronicle(x.comp, "LW_WarDeadReturned") == entries && x.comp.revenge.Contains(vendetta),
                        $"failed consumption ({fault}) did not preserve the carried request for retry");
                }

                int recorded = WarDead.StatRecorded;
                dDestroyFault = DestroyFault.DetachThenThrow;
                dRecoveryFaultFigure = w;
                dRecoveryFaultFired = false;
                bool successWithRecoveryFault = WarDead.Return(r.id, car, x.t);
                DExpect("d5", dRecoveryFaultFired, "the recovery callback did not fire after inventory insertion");
                DExpect("d5", !successWithRecoveryFault && WarDead.BodyOf(r) == body && CaravanInventoryUtility.GetOwnerOf(car, body) == owner
                    && x.comp.warDead.Count(request => request == r) == 1 && WarDead.StatReturned == returned
                    && HChronicle(x.comp, "LW_WarDeadReturned") == entries && x.comp.revenge.Contains(vendetta),
                    "the post-insertion fault did not preserve the original carried request without credit");
                DExpect("d5", WarDead.StatRecorded == recorded && x.comp.warDead.Count(request => request.pawn == r.pawn) == 1,
                    "the reentrant death notification registered another request");
                dRecoveryFaultFigure = null;
                dFaultBody = null;
                Command_Action retry = DCommands(car, w.name).SingleOrDefault(c => !c.Disabled);
                DExpect("d5", retry != null, "the recovered request has no enabled retry command");
                if (retry != null)
                {
                    DConfirm(retry);
                    DExpect("d5", body.Destroyed && WarDead.For(w.pawn) == null && WarDead.StatReturned == returned + 1
                        && HChronicle(x.comp, "LW_WarDeadReturned") == entries + 1 && !x.comp.revenge.Contains(vendetta),
                        "the recovered request did not commit exactly once on retry");
                }
                (_, WarDeadRecord committed, Caravan otherCar) = DCarried(x, x.t, FigureRole.Warlord);
                Corpse otherBody = WarDead.BodyOf(committed);
                committed.byColony = false; // Drive the goodwill callback after the real corpse is consumed.
                vendetta = x.comp.revenge.Single(p => p.causeId == committed.vendettaCause && p.factionId == committed.factionId);
                returned = WarDead.StatReturned;
                entries = HChronicle(x.comp, "LW_WarDeadReturned");
                dGoodwillFaultFired = false;
                dFaultFaction = x.f;
                DExpect("d5", WarDead.Return(committed.id, otherCar, x.t) && otherBody.Destroyed && !x.comp.warDead.Contains(committed) && WarDead.StatReturned == returned + 1,
                    "the post-consumption fault did not leave a single committed handover");
                DExpect("d5", dGoodwillFaultFired, "the post-consumption goodwill fault did not fire");
                DExpect("d5", !x.comp.revenge.Contains(vendetta) && HChronicle(x.comp, "LW_WarDeadReturned") == entries + 1,
                    "the goodwill fault prevented the independent vendetta and chronicle effects");
            }
            finally
            {
                dFaultBody = null;
                dRecoveryFaultFigure = null;
                dFaultFaction = null;
                harmony.UnpatchAll(harmony.Id);
            }
        }

        /// <summary>The grudge floor.</summary>
        private static void D6(DX x)
        {
            (Figure w, WarDeadRecord r, Caravan car) = DCarried(x, x.t, FigureRole.Warlord);
            int player = Faction.OfPlayer.loadID;
            void SetGrudge(float amount)
            {
                x.fs.grievances.RemoveAll(g => g.otherFactionId == player);
                if (amount > 0f) x.fs.grievances.Add(new Grievance { otherFactionId = player, amount = amount, reason = "test", sinceTicks = SimClock.Now });
            }
            SetGrudge(5f);
            Grievance small = x.fs.grievances.Single(g => g.otherFactionId == player);
            var second = new Grievance { otherFactionId = player, amount = 20f, reason = "second" };
            var unrelated = new Grievance { otherFactionId = x.u.Faction.loadID, amount = 30f, reason = "unrelated" };
            x.fs.grievances.Add(second);
            x.fs.grievances.Add(unrelated);
            DExpect("d6", WarDead.Return(r.id, car, x.t), "the return was refused");
            DExpect("d6", !x.fs.grievances.Contains(small) && small.amount == 0f && second.amount == 25f - Tuning.T.warDeadGrudgeRelief
                && second.reason == "second" && unrelated.amount == 30f && unrelated.reason == "unrelated", "relief underflowed or failed to preserve the remaining grievances");
            (Figure w2, WarDeadRecord r2, Caravan car2) = DCarried(x, x.t, FigureRole.Warlord);
            SetGrudge(5f);
            DExpect("d6", WarDead.Return(r2.id, car2, x.t) && DGrudge(x) == 0f && !x.fs.grievances.Any(g => g.otherFactionId == player), "a grudge of 5 was not cleared");
            (_, WarDeadRecord empty, Caravan emptyCar) = DCarried(x, x.t, FigureRole.Warlord);
            SetGrudge(0f);
            DExpect("d6", WarDead.Return(empty.id, emptyCar, x.t), "the empty-grudge return was refused");
            DExpect("d6", !x.fs.grievances.Any(g => g.otherFactionId == player), $"a grievance made from none: {x.fs.grievances.Count(g => g.otherFactionId == player)}");
            // A colony's kill of a non-warlord eases nothing.
            (Figure w3, WarDeadRecord r3, Caravan car3) = DCarried(x, x.t, FigureRole.Traveller);
            DExpect("d6", r3.byColony && !r3.eases, $"precondition: traveller byColony {r3.byColony}, eases {r3.eases}");
            SetGrudge(20f);
            DExpect("d6", WarDead.Return(r3.id, car3, x.t), "the traveller's return was refused");
            DExpect("d6", System.Math.Abs(DGrudge(x) - 20f) < 0.01f, $"a traveller killed by the colony eased the grudge: 20 -> {DGrudge(x)}");
        }

        /// <summary>The vendetta.</summary>
        private static void D7(DX x)
        {
            LivingWorldComponent comp = x.comp;
            (Figure w, WarDeadRecord r, Caravan car) = DCarried(x, x.t, FigureRole.Warlord);
            int cause = r.vendettaCause;
            DExpect("d7", cause >= 0 && comp.revenge.Any(p => p.causeId == cause && p.factionId == x.f.loadID), $"precondition: vendetta cause {cause}");
            // Another faction's vendetta with the same cause stays.
            comp.revenge.Add(new PendingRevenge { factionId = x.u.Faction.loadID, homeId = x.u.ID, fireTicks = DNow + GenDate.TicksPerDay * 6, causeId = cause });
            var unrelated = new PendingRevenge { factionId = x.f.loadID, homeId = x.t.ID, fireTicks = DNow + GenDate.TicksPerDay * 6, causeId = cause + 1 };
            comp.revenge.Add(unrelated);
            DExpect("d7", WarDead.Return(r.id, car, x.t), "the return was refused");
            DExpect("d7", !comp.revenge.Any(p => p.causeId == cause && p.factionId == x.f.loadID), "the kill's vendetta is still pending after the return");
            DExpect("d7", comp.revenge.Count(p => p.factionId == x.u.Faction.loadID) == 1, "another faction's vendetta was called off");
            DExpect("d7", comp.revenge.Contains(unrelated), "a different cause for the same faction was called off");
            // Already handed to the storyteller.
            (Figure w2, WarDeadRecord r2, Caravan car2) = DCarried(x, x.t, FigureRole.Warlord);
            PendingRevenge entry = comp.revenge.FirstOrDefault(p => p.causeId == r2.vendettaCause && p.factionId == x.f.loadID);
            DExpect("d7", entry != null, "precondition: the second kill's vendetta");
            if (entry != null)
            {
                entry.queued = true;
                DQueueRevenge(x, x.f);
                DExpect("d7", HQueuedRevenge(x.f) == 1, "precondition: the queued raid");
            }
            DExpect("d7", WarDead.Return(r2.id, car2, x.t), "the second return was refused");
            DExpect("d7", !comp.revenge.Any(p => p.causeId == r2.vendettaCause && p.factionId == x.f.loadID) && HQueuedRevenge(x.f) == 0,
                $"the queued vendetta: {comp.revenge.Count(p => p.causeId == r2.vendettaCause && p.factionId == x.f.loadID)} entries, {HQueuedRevenge(x.f)} queued raids");
            // A captive figure's death: the scheduled cause belongs to that body before the ask.
            HPurgeAllRevenge(comp);
            Figure c = DW(x, FigureRole.Warlord);
            c.pawn.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Prisoner);
            Caravan car3 = DCar(x, x.t.Tile);
            car3.AddPawn(c.pawn, addCarriedPawnToWorldPawnsIfAny: true);
            if (!Find.WorldPawns.Contains(c.pawn)) Find.WorldPawns.PassToWorld(c.pawn, PawnDiscardDecideMode.KeepForever);
            c.pawn.Kill(null);
            WarDeadRecord rc = WarDead.For(c.pawn);
            DExpect("d7", rc != null && rc.captive && rc.vendettaCause < 0, $"precondition: the captive's request {(rc == null ? "missing" : $"captive {rc.captive}, cause {rc.vendettaCause}")}");
            if (rc == null) return;
            Corpse captiveBody = WarDead.BodyOf(rc);
            DExpect("d7", WarDead.CarriedBy(rc) == car3, "precondition: the captive's corpse did not stay in the caravan");
            WarDead.DailyCheck(comp);
            DExpect("d7", !rc.asked, "the ask ran before the prisoner sweep processed the death");
            List<Command_Action> beforeAsk = DCommands(car3, c.name);
            DExpect("d7", beforeAsk.Count == 1 && beforeAsk[0].Disabled && beforeAsk[0].disabledReason == "LW_WarDead_CaptivePending".Translate().Resolve(),
                "the captive's handover was available before the daily ask");
            DExpect("d7", !WarDead.Return(rc.id, car3, x.t) && comp.warDead.Contains(rc) && !captiveBody.Destroyed, "the callback returned the captive before the cause was resolved");
            Prisoners.DailyCheck(comp);
            DExpect("d7", rc.captiveCauseVerified && rc.vendettaCause >= 0, "the prisoner sweep did not verify the cause");
            WarDead.DailyCheck(comp);
            PendingRevenge found = comp.revenge.FirstOrDefault(p => p.factionId == x.f.loadID && p.figureId < 0 && p.lw_rescuePawn < 0);
            DExpect("d7", found != null, "precondition: the captive's death scheduled no vendetta");
            DExpect("d7", rc != null && found != null && rc.vendettaCause == found.causeId, $"the captive's vendetta cause {rc?.vendettaCause}, the vendetta's {found?.causeId}");
            if (found == null) return;
            List<Command_Action> afterAsk = DCommands(car3, c.name);
            DExpect("d7", afterAsk.Count == 1 && !afterAsk[0].Disabled, "the captive's handover stayed unavailable after the daily ask");
            if (afterAsk.Count == 1 && !afterAsk[0].Disabled) DConfirm(afterAsk[0]);
            DExpect("d7", captiveBody.Destroyed && !comp.warDead.Contains(rc), "the captive's return was refused after the ask");
            DExpect("d7", !comp.revenge.Any(p => p.causeId == found.causeId && p.factionId == x.f.loadID), "the captive's vendetta stands after the return");
        }

        /// <summary>A feud laid down.</summary>
        private static void D8(DX x)
        {
            LivingWorldComponent comp = x.comp;
            (Figure w, WarDeadRecord r, Caravan car) = DCarried(x, x.t, FigureRole.Warlord, 50f);
            Figure a = comp.figures.FirstOrDefault(g => g.FeudOpen && g.avenges == w.name);
            DExpect("d8", a != null && a.heirOfFallen, $"precondition: avenger {(a == null ? "none" : $"heir {a.heirOfFallen}")}");
            if (a == null) return;
            int laid = HChronicle(comp, "LW_FeudLaidToRest");
            Pawn hunted = a.nemesis;
            Feuds.Hunters[a.pawn] = hunted;
            comp.revenge.RemoveAll(p => p.factionId == x.f.loadID);
            comp.revenge.Add(new PendingRevenge { factionId = x.f.loadID, homeId = a.homeId, figureId = a.id, queued = true });
            DQueueRevenge(x, x.f);
            DExpect("d8", WarDead.Return(r.id, car, x.t), "the return was refused");
            DExpect("d8", !a.FeudOpen && a.status == FigureStatus.Active, $"the avenger: feud open {a.FeudOpen}, {a.status}");
            DExpect("d8", HChronicle(comp, "LW_FeudLaidToRest") == laid + 1, "the oath laid down is not in the chronicle");
            ChronicleEntry home = comp.chronicle.entries.FindLast(e => e.defName == "LW_WarDeadReturned"), rested = comp.chronicle.entries.FindLast(e => e.defName == "LW_FeudLaidToRest");
            DExpect("d8", home != null && rested != null && home.id < rested.id, $"the oath's end (entry {rested?.id}) is told before the return that brought it (entry {home?.id})");
            DExpect("d8", comp.feudEnded.ContainsKey(a.homeId), "no cooldown for the avenger's town");
            DExpect("d8", WarDead.LastFeudRest == FeudRest.Ended, $"LastFeudRest {WarDead.LastFeudRest}");
            DExpect("d8", !Feuds.Hunters.ContainsKey(a.pawn) && hunted.needs.mood.thoughts.memories.Memories.Any(m => m.def == LWThoughtDefOf.LW_FeudOver),
                "the heir's target or feud-over memory was not updated");
            DExpect("d8", !comp.revenge.Any(p => p.figureId == a.id) && HQueuedRevenge(x.f) == 0, "the heir's queued return raid stands");
            List<Letter> letters = DLetters(x, DReturnedLabel(w.name));
            DExpect("d8", letters.Count == 1 && DText(letters[0]).Contains(DPlain("LW_WarDeadReturned_FeudEnded".Translate(a.name.Named("AVENGER"), w.name.Named("NAME"))).Trim()), "the letter has no clause for the feud ended");
        }

        /// <summary>A feud softened.</summary>
        private static void D9(DX x)
        {
            LivingWorldComponent comp = x.comp;
            (Figure w, WarDeadRecord r, Caravan car) = DCarried(x, x.t, FigureRole.Warlord, 25f);
            Figure a = comp.figures.FirstOrDefault(g => g.FeudOpen && g.avenges == w.name);
            DExpect("d9", a != null, "precondition: no avenger sworn");
            if (a == null) return;
            a.heirOfFallen = false;
            a.feudReturns = 0;
            comp.revenge.RemoveAll(p => p.factionId == x.f.loadID);
            comp.revenge.Add(new PendingRevenge { factionId = x.f.loadID, homeId = a.homeId, fireTicks = DNow + GenDate.TicksPerDay * 6, causeId = a.deeds.Count > 0 ? a.deeds[0] : -1, figureId = a.id, queued = true });
            DQueueRevenge(x, x.f);
            DExpect("d9", WarDead.Return(r.id, car, x.t), "the return was refused");
            DExpect("d9", a.FeudOpen && a.Alive, $"the comrade's oath: open {a.FeudOpen}, alive {a.Alive}");
            DExpect("d9", a.feudReturns == Feuds.MaxReturns, $"feudReturns {a.feudReturns}");
            DExpect("d9", !comp.revenge.Any(p => p.figureId == a.id) && HQueuedRevenge(x.f) == 0, "the return raid stands");
            DExpect("d9", WarDead.LastFeudRest == FeudRest.Softened, $"LastFeudRest {WarDead.LastFeudRest}");
            DExpect("d9", DText(DLetters(x, DReturnedLabel(w.name)).Single()).Contains(
                DPlain("LW_WarDeadReturned_FeudSoftened".Translate(a.name.Named("AVENGER"), a.nemesisName.Named("SLAYER"), w.name.Named("NAME"))).Trim()),
                "the letter has no clause for the comrade's feud");
        }

        /// <summary>A rotting body counts.</summary>
        private static void D10(DX x)
        {
            (Figure w, WarDeadRecord r, Caravan car) = DCarried(x, x.t, FigureRole.Traveller);
            Corpse body = WarDead.BodyOf(r);
            CompRottable rot = body.TryGetComp<CompRottable>();
            rot.RotImmediately(RotStage.Rotting);
            DExpect("d10", body.GetRotStage() == RotStage.Rotting && DCommands(car, w.name).Any(c => !c.Disabled), "the caravan cannot return a rotting body");
            rot.RotImmediately(RotStage.Dessicated);
            DExpect("d10", body.GetRotStage() == RotStage.Dessicated, $"precondition: the body is {body.GetRotStage()}");
            List<Command_Action> commands = DCommands(car, w.name);
            DExpect("d10", commands.Count == 1 && !commands[0].Disabled, $"a dried body: {commands.Count} commands, disabled {(commands.Count == 1 ? commands[0].Disabled.ToString() : "-")}");
            DExpect("d10", WarDead.Return(r.id, car, x.t) && body.Destroyed, "a dried body was not returned");
        }

        /// <summary>Lost on the way.</summary>
        private static void D11(DX x)
        {
            LivingWorldComponent comp = x.comp;
            (Figure w, WarDeadRecord r, Caravan car) = DCarried(x, x.t, FigureRole.Traveller);
            WarDead.DailyCheck(comp);
            DExpect("d11", r.asked, "precondition: the request was not asked");
            Corpse body = WarDead.BodyOf(r);
            body.Destroy();
            DExpect("d11", DCommands(car, w.name).Count == 0, "a command for a body that is gone");
            string lost = "LW_WarDeadEnd_Lost".Translate(w.name.Named("NAME"), x.t.Label.Named("HOME")).Resolve();
            DClearMessages(x);
            int letters = Find.LetterStack.LettersListForReading.Count;
            WarDead.DailyCheck(comp);
            DExpect("d11", !comp.warDead.Contains(r) && BMsg(lost) == 1, $"an asked request lost: left {comp.warDead.Contains(r)}, {BMsg(lost)} messages");
            DExpect("d11", Find.LetterStack.LettersListForReading.Count == letters, "a letter for a lost body");
            // Never asked: no message.
            (Figure w2, WarDeadRecord r2, Caravan car2) = DCarried(x, x.t, FigureRole.Traveller);
            WarDead.BodyOf(r2).Destroy();
            DClearMessages(x);
            WarDead.DailyCheck(comp);
            DExpect("d11", !comp.warDead.Contains(r2) && DMessageCount(x) == 0, $"a request lost before it was asked: left {comp.warDead.Contains(r2)}, {DMessageCount(x)} messages");
            // The pawn gone with the body.
            (Figure w3, WarDeadRecord r3, Caravan car3) = DCarried(x, x.t, FigureRole.Traveller);
            HDropPawn(w3.pawn);
            DExpect("d11", WarDead.Validate(r3) == WarDeadEnd.Lost, $"a discarded pawn: {WarDead.Validate(r3)}");
            DExpect("d11", WarDead.BodyOf(r3) == null, "a body for a discarded pawn");
        }

        /// <summary>Only the identified body counts.</summary>
        private static void D12(DX x)
        {
            Pawn colonist = DColonist(x);
            Figure w = DW(x, FigureRole.Traveller);
            DKill(w, colonist);
            WarDeadRecord r = WarDead.For(w.pawn);
            if (r == null) throw new System.Exception("precondition: the kill made no request");
            Pawn other = DSpawn(x, DFresh(x, x.f));
            other.Name = w.pawn.Name;
            other.Kill(null);
            Corpse otherBody = other.Corpse;
            DExpect("d12", otherBody != null && otherBody != w.pawn.Corpse && otherBody.InnerPawn.Name == w.pawn.Name, "precondition: the other corpse");
            Caravan car = DCar(x, x.t.Tile);
            DPut(otherBody, car);
            DExpect("d12", DCommands(car, w.name).Count == 0, "a command for another corpse of the same name");
            DCarry(r, car);
            DExpect("d12", DCommands(car, w.name).Count == 1, "no command once the identified body is carried too");
            Corpse mine = WarDead.BodyOf(r);
            DExpect("d12", WarDead.Return(r.id, car, x.t), "the return was refused");
            DExpect("d12", mine.Destroyed && !otherBody.Destroyed, $"the identified body destroyed {mine.Destroyed}, the other {otherBody.Destroyed}");

            Figure rekilled = DW(x, FigureRole.Traveller);
            DKill(rekilled, colonist);
            WarDeadRecord original = WarDead.For(rekilled.pawn) ?? throw new System.Exception("precondition: the first death made no request");
            Corpse first = WarDead.BodyOf(original);
            WarDead.DailyCheck(x.comp);
            DExpect("d12", ResurrectionUtility.TryResurrect(rekilled.pawn), "precondition: the resurrection failed");
            DKill(rekilled, colonist);
            Corpse second = rekilled.pawn.Corpse;
            DExpect("d12", second != null && second != first && first.Destroyed, "precondition: the second death left no new corpse");
            DPut(second, car);
            DExpect("d12", WarDead.BodyOf(original) == null && !WarDead.Return(original.id, car, x.t) && !second.Destroyed,
                "the old request accepted a replacement corpse before the daily sweep");
        }

        /// <summary>Revived, gone, lapsed.</summary>
        private static void D13(DX x)
        {
            LivingWorldComponent comp = x.comp;
            Pawn colonist = DColonist(x);
            Figure w = DW(x, FigureRole.Traveller);
            DKill(w, colonist);
            WarDeadRecord r = WarDead.For(w.pawn);
            if (r == null) throw new System.Exception("precondition: the kill made no request");
            WarDead.DailyCheck(comp);
            DExpect("d13", r.asked, "precondition: the revived figure's request was never asked");
            int ended = WarDead.StatEnded;
            DExpect("d13", ResurrectionUtility.TryResurrect(w.pawn), "precondition: the resurrection failed");
            DExpect("d13", WarDead.Validate(r) == WarDeadEnd.Revived, $"a resurrected pawn validates as {WarDead.Validate(r)}");
            DClearMessages(x);
            WarDead.DailyCheck(comp);
            DExpect("d13", !comp.warDead.Contains(r) && WarDead.StatEnded == ended + 1 && DMessageCount(x) == 0, $"a revived figure: left {comp.warDead.Contains(r)}, StatEnded {ended} -> {WarDead.StatEnded}, {DMessageCount(x)} messages");
            DExpect("d13", !WarDead.Return(r.id, DCar(x, x.t.Tile), x.t), "a revived figure's body was returned");
            // The people are no more.
            (Figure w2, WarDeadRecord r2, Caravan car2) = DCarried(x, x.t, FigureRole.Traveller);
            WarDead.DailyCheck(comp);
            x.f.defeated = true;
            ended = WarDead.StatEnded;
            DClearMessages(x);
            DExpect("d13", WarDead.Validate(r2) == WarDeadEnd.TownGone, $"a defeated faction: {WarDead.Validate(r2)}");
            WarDead.DailyCheck(comp);
            string gone = "LW_WarDeadEnd_TownGone".Translate(w2.name.Named("NAME")).Resolve();
            DExpect("d13", !comp.warDead.Contains(r2) && WarDead.StatEnded == ended + 1 && BMsg(gone) == 1, $"a defeated faction: left {comp.warDead.Contains(r2)}, StatEnded {ended} -> {WarDead.StatEnded}, {BMsg(gone)} messages");
            WarDead.DailyCheck(comp);
            DExpect("d13", WarDead.StatEnded == ended + 1 && BMsg(gone) == 1, "a request ended twice");
            x.f.defeated = false;
            // The deadline passed.
            (Figure w3, WarDeadRecord r3, Caravan car3) = DCarried(x, x.t, FigureRole.Traveller);
            WarDead.DailyCheck(comp);
            r3.deadlineTick = DNow - 1;
            ended = WarDead.StatEnded;
            DClearMessages(x);
            WarDead.DailyCheck(comp);
            string lapsed = "LW_WarDeadEnd_Lapsed".Translate(w3.name.Named("NAME"), x.f.Name.Named("FACTION")).Resolve();
            DExpect("d13", !comp.warDead.Contains(r3) && WarDead.StatEnded == ended + 1 && BMsg(lapsed) == 1, $"a lapsed request: left {comp.warDead.Contains(r3)}, StatEnded {ended} -> {WarDead.StatEnded}, {BMsg(lapsed)} messages");
            WarDead.DailyCheck(comp);
            DExpect("d13", WarDead.StatEnded == ended + 1 && BMsg(lapsed) == 1, "a lapsed request ended twice");
            // Raised from the dead, captured and recruited: one of the colony's own, whose body their old people do not ask for.
            Figure w4 = DW(x, FigureRole.Traveller);
            DKill(w4, colonist);
            DExpect("d13", w4.status == FigureStatus.Dead && ResurrectionUtility.TryResurrect(w4.pawn), $"precondition: the figure is {w4.status} or did not rise");
            WarDead.DailyCheck(comp);
            w4.pawn.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Prisoner);
            DExpect("d13", w4.status == FigureStatus.Captured, $"raised and captured, the figure is {w4.status}");
            w4.pawn.guest.SetGuestStatus(null);
            w4.pawn.SetFaction(Faction.OfPlayer);
            DExpect("d13", w4.status == FigureStatus.Joined, $"raised and recruited, the figure is {w4.status}");
            DKill(w4, null);
            DExpect("d13", WarDead.For(w4.pawn) == null, "the old people ask for the body of a colonist");
        }

        /// <summary>The way into enemy country.</summary>
        private static void D14(DX x)
        {
            (Figure w, WarDeadRecord r, Caravan car) = DCarried(x, x.t2, FigureRole.Traveller);
            string truce = "LW_WarDead_Truce".Translate(w.name.Named("NAME"), x.t.Label.Named("HOME")).Resolve();
            List<FloatMenuOption> options = x.t.GetFloatMenuOptions(car).Where(o => o.Label == truce).ToList();
            DExpect("d14", options.Count == 1, $"{options.Count} truce options for a caravan carrying the body to a hostile town");
            if (options.Count == 1)
            {
                options[0].action();
                DExpect("d14", car.pather.Moving && car.pather.Destination == x.t.Tile, $"after the option: moving {car.pather.Moving}, destination {car.pather.Destination}");
                DExpect("d14", car.pather.ArrivalAction == null, "an arrival action was set");
                DExpect("d14", BMsg("LW_WarDead_TruceMsg".Translate(w.name.Named("NAME"), x.t.Label.Named("HOME")).Resolve()) == 1, "the route sent no truce message");
                car.pather.StopDead();
                Caravan spare = DCar(x, x.t2.Tile);
                DCarry(r, spare);
                options[0].action();
                DExpect("d14", !car.pather.Moving, "a stale truce option routed a caravan without the body");
                DCarry(r, car);
                x.t.SetFaction(x.u.Faction);
                options[0].action();
                DExpect("d14", !car.pather.Moving, "a stale truce option routed to a town that changed hands");
                x.t.SetFaction(x.tFaction);
            }
            Caravan bare = DCar(x, x.t2.Tile);
            DExpect("d14", x.t.GetFloatMenuOptions(bare).All(o => o.Label != truce), "an option for a caravan without the body");
            int deadline = r.deadlineTick;
            r.deadlineTick = DNow - 1;
            DExpect("d14", x.t.GetFloatMenuOptions(car).All(o => o.Label != truce), "an option for a lapsed request");
            r.deadlineTick = deadline;
            DStance(x.f, 0, false);
            DExpect("d14", x.t.GetFloatMenuOptions(car).All(o => o.Label != truce), "an option for a faction not at war");
        }

        /// <summary>Off, removal, legibility.</summary>
        private static void D15(DX x)
        {
            LivingWorldComponent comp = x.comp;
            (Figure w, WarDeadRecord r, Caravan car) = DCarried(x, x.t, FigureRole.Traveller);
            // The Region page, the town and the body.
            List<Matter> rows = OpenMatters.Build(DNow).Where(m => m.kind == MatterKind.WarDead && m.sortId == r.id).ToList();
            DExpect("d15", rows.Count == 1, $"{rows.Count} rows for the request");
            if (rows.Count == 1)
                DExpect("d15", rows[0].target.WorldObject == car && rows[0].dueTick == r.deadlineTick && rows[0].what.Contains(w.name) && rows[0].what.Contains(r.homeName), $"the carried row: target {rows[0].target}, due {rows[0].dueTick}/{r.deadlineTick}, '{rows[0].what}'");
            Corpse body = WarDead.BodyOf(r);
            body.holdingOwner.Remove(body);
            GenSpawn.Spawn(body, DCell(x.map), x.map);
            rows = OpenMatters.Build(DNow).Where(m => m.kind == MatterKind.WarDead && m.sortId == r.id).ToList();
            DExpect("d15", rows.Count == 1 && rows[0].target.Thing == body, $"the row of a body at home: {rows.Count} rows, target {(rows.Count == 1 ? rows[0].target.ToString() : "-")}");
            string line = WarDead.CorpseLine(body);
            DExpect("d15", line != null && line.Contains(r.homeName), $"the body's line: {line}");
            DExpect("d15", body.GetInspectString().Contains(line ?? "?"), "the body's inspect text lacks the line");
            string town = string.Join("\n", x.tl.InspectLines().Select(l => l.text));
            DExpect("d15", town.Contains(w.name), $"the town's inspect text lacks the name: {town}");
            Log.Message($"{DT}d15 lines: town '{WarDead.TownLine(x.tl)}', body '{line}', row '{rows.FirstOrDefault()?.what}' / '{rows.FirstOrDefault()?.due}'");
            DExpect("d15", WarDead.TownLine(x.t2l) == null, "a line at a town that is not the home");
            // The setting off: the daily check ends it silently.
            WarDead.DailyCheck(comp);
            DExpect("d15", r.asked, "precondition: the request was never asked");
            LivingWorldMod.Stored.warDead = false;
            DClearMessages(x);
            DExpect("d15", !WarDead.Return(r.id, car, x.t) && comp.warDead.Contains(r) && BMsg("LW_WarDead_Unavailable".Translate().Resolve()) == 1,
                "the disabled setting did not refuse stale confirmation distinctly");
            DClearMessages(x);
            DExpect("d15", OpenMatters.Build(DNow).All(m => m.kind != MatterKind.WarDead) && WarDead.CorpseLine(body) == null && WarDead.TownLine(x.tl) == null,
                "live request UI with the part off before the sweep");
            int letters = Find.LetterStack.LettersListForReading.Count;
            WarDead.DailyCheck(comp);
            DExpect("d15", comp.warDead.Count == 0 && !body.Destroyed && DMessageCount(x) == 0 && Find.LetterStack.LettersListForReading.Count == letters,
                $"the part off: {comp.warDead.Count} requests, {DMessageCount(x)} messages, corpse destroyed {body.Destroyed}");
            LivingWorldMod.Stored.warDead = true;
        }

        // Removal affects other features. Run it on the disposable reloaded game after the plan's other checks.
        private static IEnumerable<string> DCheckRemoval()
        {
            int before = problems.Count;
            Rand.PushState(0x5744000f);
            try
            {
                DRemoval();
                if (d15LegibilityPassed && problems.Count == before) dCases++;
            }
            catch (System.Exception e)
            {
                problems.Add($"d15: removal threw {e.GetType().Name}: {e.Message}");
                Log.Message($"{DT}d15: removal threw {e}");
            }
            finally
            {
                Rand.PopState();
            }
            Log.Message($"{DT}cases={dCases}/16");
            string[] expected = { "d17", "d18", "d19", "d20", "d21", "d22", "d23", "d24", "d26" };
            int passed = 0;
            foreach (string id in expected)
            {
                if (!deathCaseResults.TryGetValue(id, out bool ok)) problems.Add($"wardead {id} missing");
                else if (ok) passed++;
            }
            Log.Message($"{DT}death compatibility cases={passed}/{expected.Length}");
            if (dCases != 16) problems.Add($"wardead cases={dCases}/16");
            return problems.Skip(before).ToArray();
        }

        private static void DRemoval()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Map map = Neighbourhood.Home;
            DX x = map == null ? null : DFixture(comp, map);
            if (x == null) throw new System.Exception("no removal fixture in the disposable save");
            (_, WarDeadRecord r, Caravan car) = DCarried(x, x.t, FigureRole.Traveller);
            Corpse body = WarDead.BodyOf(r);
            WarDead.DailyCheck(comp);
            DExpect("d15", r.asked, "precondition: the removal request was never asked");
            Letter ask = DLetters(x, DAskLabel(r.name)).Single();
            DClearMessages(x);
            LivingWorldMod.PrepareForRemoval();
            DExpect("d15", comp.preparedForRemoval && !comp.warDead.Contains(r), "the request survived the real preparation for removal");
            DExpect("d15", !body.Destroyed && CaravanInventoryUtility.GetOwnerOf(car, body) != null, "preparing for removal consumed the corpse");
            DExpect("d15", Find.LetterStack.LettersListForReading.Contains(ask) && BLive().Where(m => !x.messages.Contains(m)).All(m => !m.text.Contains(r.name)),
                "removal sent a request-specific message or removed its vanilla letter");
            var off = (LivingWorldSettings)AccessTools.Field(typeof(LivingWorldMod), "Off").GetValue(null);
            DExpect("d15", !off.warDead, "a save prepared for removal runs with the part on");
        }

        // ---- across the save ----

        private sealed record DSaveRequest(int Id, int FigureId, int PawnId, int CorpseId, string Fields);
        private static DSaveRequest dSaved, dLegacyMap, dLegacyCaravan;
        private static int dHome2Id = -1, dCaravanId = -1, dMapId = -1, dLostId = -1;
        private static bool dSaveReady;
        private static HashSet<int> dLetterIds;

        private static string DDescribe(WarDeadRecord r) =>
            $"{r.id}/{r.figureId}/{r.factionId}/{r.homeId}/{r.diedTick}/{r.deadlineTick}/{r.vendettaCause}/{r.corpseId}/{r.name}/{r.roleLabel}/{r.homeName}/{r.factionName}/{r.asked}/{r.captive}/{r.byColony}/{r.eases}";

        private static DSaveRequest DSaveBody(DX x, Figure figure, WarDeadRecord request)
        {
            DSaveRequest saved = new DSaveRequest(request.id, figure.id, figure.pawn.thingIDNumber, request.corpseId, DDescribe(request));
            x.kept.Add(request);
            x.pawns.Remove(figure.pawn);
            x.figuresBefore.Add(figure);
            figure.deeds.Clear();
            x.figureFields[figure] = HValueFields(figure);
            return saved;
        }

        private static void WarDeadBeforeSave()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Map map = Neighbourhood.Home;
            DX x = null;
            int before = problems.Count;
            bool armed = WarDead.Armed;
            dSaved = dLegacyMap = dLegacyCaravan = null;
            dSaveReady = false;
            Rand.PushState(0x57440010);
            try
            {
                x = map == null ? null : DFixture(comp, map);
                if (x == null) throw new System.Exception("no fixture before the save");
                Pawn colonist = DColonist(x);
                Figure w = DW(x, FigureRole.Warlord);
                DKill(w, colonist);
                WarDeadRecord r = WarDead.For(w.pawn);
                Figure lost = DW(x, FigureRole.Traveller);
                DKill(lost, colonist);
                WarDeadRecord rl = WarDead.For(lost.pawn);
                Figure mapped = DW(x, FigureRole.Traveller);
                DKill(mapped, colonist);
                WarDeadRecord rm = WarDead.For(mapped.pawn);
                Figure carried = DW(x, FigureRole.Traveller);
                DKill(carried, colonist);
                WarDeadRecord rc = WarDead.For(carried.pawn);
                if (r == null || rl == null || rm == null || rc == null) throw new System.Exception("a kill made no request");
                Caravan car = DCar(x, x.t2.Tile);
                DCarry(r, car);
                DCarry(rc, car);
                WarDead.DailyCheck(comp);
                dLetterIds = DNewLetters(x).Select(l => l.ID).ToHashSet();
                DExpect("d16", r.asked && dLetterIds.Count > 0, "precondition: no fixture letter before the save");
                r.captive = true;
                DExpect("d16", r.vendettaCause > 0 && r.vendettaCause < comp.IdHighWater, "precondition: the warlord's death did not issue a vendetta cause ID");
                r.homeId = 987654; // gone: any town of theirs takes the body, so T2's command is enabled
                rc.homeId = r.homeId;
                if (WarDead.CarriedBy(r) != car || WarDead.CarriedBy(rc) != car) throw new System.Exception("a carried body is not in the caravan");
                if (WarDead.BodyOf(rm) is not { Spawned: true } onMap || onMap.Map != map || onMap.timeOfDeath != rm.diedTick
                    || WarDead.BodyOf(rc).timeOfDeath != rc.diedTick)
                    throw new System.Exception("the pawn-only bodies do not have the expected holders and death ticks");
                dHome2Id = x.t2.ID;
                dCaravanId = car.ID;
                dMapId = map.uniqueID;
                // The saved ID must load even if the corpse's vanilla age was adjusted after death.
                WarDead.BodyOf(r).timeOfDeath--;
                dLostId = rl.id;
                // This request's body is destroyed and its pawn discarded: nothing of it can be saved.
                HDropPawn(lost.pawn);
                x.pawns.Remove(lost.pawn);
                // What the save must keep stays out of the clean-up below.
                dSaved = DSaveBody(x, w, r);
                dLegacyMap = DSaveBody(x, mapped, rm);
                dLegacyCaravan = DSaveBody(x, carried, rc);
                // Scribe omits the default field. Reload both pawn-only requests through the normal save path.
                rm.corpseId = rc.corpseId = -1;
                x.kept.Add(rl);
                x.caravans.Remove(car);
            }
            catch (System.Exception e)
            {
                problems.Add($"d16: before the save {e.GetType().Name}: {e.Message}");
                Log.Message($"{DT}d16: before the save {e}");
            }
            finally
            {
                if (x != null)
                {
                    DClean(x, "d16");
                    DSafe("d16", () => DRestoreWorld(x));
                    comp.warDead.AddRange(x.kept);
                }
                dSaveReady = problems.Count == before && dSaved != null && dLegacyMap != null && dLegacyCaravan != null;
                WarDead.Armed = armed;
                Rand.PopState();
            }
        }

        private static void DReloadBody(LivingWorldComponent comp, DSaveRequest saved, Pawn[] dead, Caravan car)
        {
            WarDeadRecord r = comp.warDead.FirstOrDefault(g => g.id == saved.Id);
            Pawn[] matches = dead.Where(p => p.thingIDNumber == saved.PawnId).ToArray();
            DExpect("d16", r != null && DDescribe(r) == saved.Fields, $"the request: {(r == null ? "missing" : DDescribe(r))} / {saved.Fields}");
            DExpect("d16", Figures.ById(saved.FigureId) != null, $"fixture figure {saved.FigureId} is gone after the load");
            if (r == null) return;
            DExpect("d16", matches.Length == 1 && matches[0] == r.pawn, $"the dead pawn: id {r.pawn?.thingIDNumber}/{saved.PawnId}, {matches.Length} matching IDs in the world's dead");
            Corpse body = WarDead.BodyOf(r);
            DExpect("d16", body != null && body.InnerPawn == r.pawn && body.thingIDNumber == saved.CorpseId,
                $"request {r.id}: the loaded corpse does not match the saved corpse and pawn");
            WarDeadEnd? end = WarDead.Validate(r);
            DExpect("d16", end == null, $"request {r.id} validates as {end}");
            if (saved == dSaved)
                DExpect("d16", r.captive && !r.captiveCauseVerified, "an older captive link became verified on load");
            if (saved == dLegacyMap)
            {
                DExpect("d16", body is { Spawned: true } && body.Map.uniqueID == dMapId, "the pawn-only mapped corpse is off its saved map");
                return;
            }
            Pawn holder = (body?.ParentHolder as Pawn_InventoryTracker)?.pawn;
            DExpect("d16", holder != null && car != null && WarDead.CarriedBy(r) == car && car.PawnsListForReading.Contains(holder),
                $"request {r.id}: the body is not in the saved caravan's inventory");
            List<Command_Action> commands = car == null ? new List<Command_Action>() : DCommands(car, r.name);
            DExpect("d16", commands.Count == 1 && !commands[0].Disabled, $"request {r.id}: the command at T2: {commands.Count}, disabled {(commands.Count == 1 ? commands[0].Disabled.ToString() : "-")}");
        }

        private static void WarDeadAfterReload()
        {
            AutoTest.Checks.Add(DCheckRemoval);
            DSaveRequest[] saved = new[] { dSaved, dLegacyMap, dLegacyCaravan };
            if (saved.All(s => s == null))
            {
                problems.Add("d16: reload reached without a saved fixture");
                return;
            }
            int before = problems.Count;
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            DExpect("d16", comp.CanAllocate, $"the reload blocked ID allocation at {comp.IdHighWater}");
            Caravan car = Find.WorldObjects.Caravans.FirstOrDefault(c => c.ID == dCaravanId);
            Pawn[] dead = Find.WorldPawns.AllPawnsDead.Where(p => saved.Any(r => r?.PawnId == p.thingIDNumber)).ToArray();
            try
            {
                DExpect("d16", !comp.warDead.Any(g => g.id == dLostId), "the request of the discarded pawn survived the load");
                DExpect("d16", !Find.LetterStack.LettersListForReading.Concat(Find.Archive.ArchivablesListForReading.OfType<Letter>()).Any(l => dLetterIds.Contains(l.ID)),
                    "a fixture letter survived the save");
                DExpect("d16", car != null, "the caravan is gone after the load");
                Settlement t2 = LivingWorldComponent.WorldObjectById(dHome2Id) as Settlement;
                DExpect("d16", t2?.GetComponent<CompSettlementLife>() != null, "the saved T2 or its settlement comp is missing");
                DExpect("d16", t2 != null && car != null && car.Tile == t2.Tile, "the saved caravan is away from T2");
                foreach (DSaveRequest request in saved)
                    if (request != null) DReloadBody(comp, request, dead, car);
            }
            catch (System.Exception e)
            {
                problems.Add($"d16: after the reload {e.GetType().Name}: {e.Message}");
                Log.Message($"{DT}d16: after the reload {e}");
            }
            finally
            {
                DSafe("d16", () =>
                {
                    comp.warDead.RemoveAll(g => g.id == dLostId || saved.Any(r => r?.Id == g.id));
                    comp.figures.RemoveAll(f => saved.Any(r => r?.FigureId == f.id));
                    Figures.ResetCache();
                });
                DSafe("d16", () => RoadChecks.DisposeCaravan(car));
                foreach (Pawn p in dead) DSafe("d16", () => HDropPawn(p));
                dSaved = dLegacyMap = dLegacyCaravan = null;
                dLetterIds = null;
            }
            if (dSaveReady && problems.Count == before) dCases++;
        }
    }
}
