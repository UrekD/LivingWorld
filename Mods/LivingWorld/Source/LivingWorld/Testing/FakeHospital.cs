using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using RimWorld;
using Verse;

namespace LivingWorld.Testing;

// A name resolver keeps the fixture invisible to other mods and production probes.
internal sealed class FakeHospital : CustomMapComponent
{
    public FakeHospital(Map map) : base(map) { }

    internal static Type Resolve(string name) => name switch
    {
        "Hospital.HospitalMapComponent" or "Hospital.IncidentHelper" => typeof(FakeHospital),
        "Hospital.PatientData" => typeof(Patient),
        "Hospital.IncidentWorker_PatientArrives" or "Hospital.IncidentWorker_MassCasualtyEvent" => typeof(Worker),
        "Hospital.LordJob_VisitColonyAsPatient" => typeof(PatientJob),
        _ => null
    };

    internal sealed class PatientJob : LordJob_VisitColony
    {
        public PatientJob(Faction f) : base(f, Neighbourhood.Home.Center, 60000) { }
    }

    internal sealed class Worker
    {
        public enum MCEType { Pandemic }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public bool TryExecuteWorker(IncidentParms parms) => false;

        private Patient SpawnPatient(Map map, Pawn pawn, MCEType mode)
        {
            GenSpawn.Spawn(pawn, CellFinder.RandomClosewalkCellNear(map.Center, map, 8), map);
            pawn.health.AddHediff(HediffDefOf.Plague);
            var data = new Patient();
            map.GetComponent<FakeHospital>().PatientArrived(pawn, data);
            return data;
        }
    }

    // Two distinct random choices. Record the event instead of creating patients.
    internal sealed class MassWorker
    {
        public enum MCEType { Pandemic, Raid, Crash, Fire }
        internal readonly HashSet<MCEType> events = new();

        [MethodImpl(MethodImplOptions.NoInlining)]
        public bool TryExecuteWorker(IncidentParms parms)
        {
            if (!CanSpawnPatient((Map)parms.target)) return false;
            parms.pawnCount = Rand.Range(2, 5);
            List<Faction> options = new[] { parms.faction }.ToList();
            if (options.Count == 0) return false;
            var mode = (MCEType)Rand.Range(0, 4);
            events.Add(mode);
            return true;
        }
    }

    internal bool open, refusePlague, refuseFaction;
    internal int beds;
    public bool IsDiseaseAllowed(HediffDef disease) => !refusePlague || disease != HediffDefOf.Plague;
    public bool IsFactionAllowed(FactionDef faction) => !refuseFaction;
    public static bool CanSpawnPatient(Map map)
    {
        var hospital = map.GetComponent<FakeHospital>();
        return hospital.open && hospital.Patients.Count < hospital.beds;
    }
    public static Pawn GeneratePawn(Faction f) => TestPeople.New(f.def.basicMemberKind ?? f.RandomPawnKind(), f);
    [MethodImpl(MethodImplOptions.NoInlining)]
    public void PatientLeaves(Pawn pawn) => DismissPatient(pawn);
    [MethodImpl(MethodImplOptions.NoInlining)]
    public void PatientDied(Pawn pawn) => PatientLeftTheMap(pawn);

    internal sealed class Patient { public bool Dismissed; }
    public Dictionary<Pawn, Patient> Patients = new();

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void PatientArrived(Pawn pawn, Patient data) => Patients.Add(pawn, data);
    public void DismissPatient(Pawn pawn) => Patients[pawn].Dismissed = true;
    [MethodImpl(MethodImplOptions.NoInlining)]
    public void PatientLeftTheMap(Pawn pawn) => Patients.Remove(pawn);
    public void StopBeingPatient(Pawn pawn) => Patients.Remove(pawn);
    private void RemoveLostPatients() => Patients.Clear();
}
