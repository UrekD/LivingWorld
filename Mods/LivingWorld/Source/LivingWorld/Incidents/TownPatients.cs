using System;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI.Group;

namespace LivingWorld;

// Only numbers from this world cross a save. A patient can outstay the outbreak,
// and a healthy discharge can precede the walk off the map by several days.
internal sealed class TownPatient : IExposable
{
    internal int pawnId, townId, owner, outbreak;
    internal bool discharged;
    /// <summary>The faith they came with (Faiths.KeyOf); null in an older save.</summary>
    internal string faith;

    public void ExposeData()
    {
        Scribe_Values.Look(ref pawnId, "pawnId");
        Scribe_Values.Look(ref townId, "townId");
        Scribe_Values.Look(ref owner, "owner");
        Scribe_Values.Look(ref outbreak, "outbreak");
        Scribe_Values.Look(ref discharged, "discharged");
        Scribe_Values.Look(ref faith, "lw_faith");
    }
}

internal static class TownPatients
{
    private static MethodInfo allowed, factionAllowed, spawn;
    private static Func<Map, bool> canSpawn;
    private static Func<Faction, Pawn> generate;
    private static ConstructorInfo job;
    private static FieldInfo dismissed;
    private static object pandemic;
    internal static bool Active => pandemic != null;

    internal static void Init(Harmony harmony, Func<string, Type> resolve)
    {
        pandemic = null;
        Type component = HospitalRoster.Component;
        if (component == null) return;
        Type helper = resolve("Hospital.IncidentHelper");
        Type worker = resolve("Hospital.IncidentWorker_MassCasualtyEvent");
        Type mode = worker?.GetNestedType("MCEType");
        Type single = resolve("Hospital.IncidentWorker_PatientArrives");
        if (mode?.IsEnum != true || !Enum.IsDefined(mode, "Pandemic")
            || single?.GetMethod("TryExecuteWorker", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance,
                null, new[] { typeof(IncidentParms) }, null) is not { } arrival
            || arrival.DeclaringType != single || arrival.ReturnType != typeof(bool)
            || helper?.GetMethod("CanSpawnPatient", new[] { typeof(Map) }) is not { } check
            || helper.GetMethod("GeneratePawn", new[] { typeof(Faction) }) is not { } make
            || component.GetMethod("PatientLeaves") is not { } discharge
            || component.GetMethod("PatientDied") is not { } death) return;
        spawn = worker.GetMethod("SpawnPatient", BindingFlags.NonPublic | BindingFlags.Instance, null,
            new[] { typeof(Map), typeof(Pawn), mode }, null);
        dismissed = resolve("Hospital.PatientData")?.GetField("Dismissed");
        allowed = component.GetMethod("IsDiseaseAllowed", new[] { typeof(HediffDef) });
        factionAllowed = component.GetMethod("IsFactionAllowed", new[] { typeof(FactionDef) });
        job = resolve("Hospital.LordJob_VisitColonyAsPatient")?.GetConstructor(new[] { typeof(Faction) });
        if (spawn == null || dismissed == null || allowed?.ReturnType != typeof(bool) || allowed.IsStatic
            || factionAllowed?.ReturnType != typeof(bool) || factionAllowed.IsStatic || job == null) return;
        canSpawn = check.CreateDelegate<Func<Map, bool>>();
        generate = make.CreateDelegate<Func<Faction, Pawn>>();
        harmony.Patch(discharge, prefix: new HarmonyMethod(typeof(TownPatients), nameof(Discharge)));
        harmony.Patch(death, prefix: new HarmonyMethod(typeof(TownPatients), nameof(Died)));
        harmony.Patch(arrival, prefix: new HarmonyMethod(typeof(TownPatients), nameof(Arrival)));
        pandemic = Enum.Parse(mode, "Pandemic");
    }

    internal static bool AllowsPlague(object hospital) => !PlagueTravel.PlagueDisabled()
        && (bool)allowed.Invoke(hospital, new object[] { HediffDefOf.Plague });

    internal static bool AllowsFaction(object hospital, Faction f) => (bool)factionAllowed.Invoke(hospital, new object[] { f.def });

    // Use Hospital's own occasional single arrival. Its gate checks opening hours,
    // free beds, conditions and access. Leave unrelated visits and mass events alone.
    private static bool Arrival(IncidentParms __0, ref bool __result)
    {
        if (!Active || !Sickness.Any || !LivingWorldMod.Settings.townPatients || LivingWorldMod.PreparingForRemoval
            || __0.target is not Map map || !Neighbourhood.OnSurface(map)
            || map.GetComponent(HospitalRoster.Component) is not { } hospital || !AllowsPlague(hospital)) return true;
        foreach (var s in LivingWorldComponent.Instance.sickTowns)
        {
            if (!TryAdmit(map, hospital, s)) continue;
            __0.faction = s.Settlement.Faction;
            __result = true;
            return false;
        }
        return true;
    }

    private static bool TryAdmit(Map map, object hospital, CompSettlementLife s)
    {
        int now = SimClock.Now;
        if (!Sickness.Sick(s) || !s.Active || s.patientsSent >= 4
            || (s.patientsSent > 0 && now - s.lastPatient < 2 * GenDate.TicksPerDay)
            || !Sickness.Nearby(s.Settlement, map)) return false;
        Settlement town = s.Settlement;
        Faction f = town.Faction;
        if (f.defeated || f.HostileTo(Faction.OfPlayer)
            || f.def.defName.Contains("VREA", StringComparison.OrdinalIgnoreCase)
            || !AllowsFaction(hospital, f)
            || GenHostility.AnyHostileActiveThreatToPlayer(map) || !canSpawn(map)) return false;

        // Hospital's generator forces a fresh pawn. Its pandemic worker applies real
        // plague, registers the bed and puts this one patient in the usual drop pod.
        Pawn pawn = generate(f);
        if (!pawn.health.CanBleed || !pawn.RaceProps.Humanlike || pawn.kindDef.defName.Contains("VREA")
            || pawn.health.immunity.DiseaseContractChanceFactor(HediffDefOf.Plague) <= 0f)
        {
            Find.WorldPawns.PassToWorld(pawn, PawnDiscardDecideMode.Discard);
            return false;
        }
        var lordJob = (LordJob)job.Invoke(new object[] { f });
        spawn.Invoke(Activator.CreateInstance(spawn.DeclaringType), new object[] { map, pawn, pandemic });
        s.lastPatient = now;
        s.patientsSent++;
        var world = LivingWorldComponent.Instance;
        world.townPatients.Add(new TownPatient { pawnId = pawn.thingIDNumber, townId = town.ID, owner = f.loadID, outbreak = s.sickSince, faith = Faiths.KeyOf(pawn.Ideo) });
        PlagueTravel.Patient(world, map, town.Label, pawn);
        LordMaker.MakeNewLord(f, lordJob, map, new[] { pawn });
        MessageLines.Send("LW_PatientArrives".Translate(pawn.LabelShort.Named("NAME"), town.Label.Named("TOWN")).Resolve(),
            pawn, MessageTypeDefOf.NeutralEvent);
        return true;
    }

    // Hospital calls PatientLeaves on toil cleanup even after manual dismissal.
    private static void Discharge(object __instance, Pawn __0)
    {
        var patient = LivingWorldComponent.Instance?.townPatients.Find(p => p.pawnId == __0.thingIDNumber);
        if (patient != null && HospitalRoster.Entries(__instance)?[__0] is { } data && dismissed.GetValue(data) is false)
            patient.discharged = true;
    }

    private static void Died(Pawn __0) => Finish(__0, died: true);

    internal static void Finish(Pawn pawn, bool died)
    {
        var world = LivingWorldComponent.Instance;
        if (world == null || world.townPatients.Count == 0 || pawn == null) return;
        var patient = world.townPatients.Find(p => p.pawnId == pawn.thingIDNumber);
        if (patient == null) return;
        world.townPatients.Remove(patient);
        if (!Sickness.On || LivingWorldMod.PreparingForRemoval || world.preparedForRemoval
            || LivingWorldComponent.WorldObjectById(patient.townId) is not Settlement town
            || town.GetComponent<CompSettlementLife>() is not { Active: true } s || town.Faction?.loadID != patient.owner) return;
        if (!died)
        {
            if (!patient.discharged || pawn.Dead || pawn.IsPrisoner || pawn.Faction != town.Faction
                || (pawn.health.hediffSet.GetFirstHediffOfDef(HediffDefOf.Plague) is { } plague && !plague.FullyImmune())) return;
            if (s.sickSince == patient.outbreak) Sickness.SavedPatient(s);
            FaithSpread.CameHome(pawn, town, since: 0, patient.faith);
        }
        var def = died ? LWChronicleDefOf.LW_PatientDied : LWChronicleDefOf.LW_PatientHome;
        world.chronicle.RecordIfAvailable(def, def.text.Formatted(pawn.LabelShort.Named("NAME"), town.Label.Named("TOWN")).Resolve(),
            died ? town.Faction : Faction.OfPlayer, died ? null : town.Faction, wo: town, silent: true);
    }
}
