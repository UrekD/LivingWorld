using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using Verse;
using Verse.AI;
using Verse.AI.Group;

namespace LivingWorld
{
    internal static class GiddyUpCompat
    {
        private const string PackageId = "memegoddess.giddyup";
        private static readonly ModContentPack Mod = LoadedModManager.RunningMods.FirstOrDefault(
            pack => string.Equals(pack.PackageIdPlayerFacing, PackageId, StringComparison.OrdinalIgnoreCase));
        private static Bindings api;
        private static LinkLookup links;
        private static bool triedBindings, warned;

        internal static bool TryPrepare(Lord lord, Pawn generated, Pawn figure, out Handoff handoff)
        {
            handoff = null;
            if (Mod == null || lord == null || generated == null || figure == null) return true;
            try
            {
                // Battle mounts and existing reservations can outlive the caravan mount setting.
                Bind();
                IDictionary store = links?.Store;
                object oldData = store?[generated.thingIDNumber];
                Pawn active = Read(links?.Mount, oldData);
                Pawn reserved = Read(links?.ReservedMount, oldData);
                Pawn mount = active ?? reserved;

                // The animal's job can identify the pair even when Giddy-Up's bindings have changed.
                if (api == null)
                    return !(Alive(active) || Alive(reserved) || HasUntransferableMountWork(lord.Map, store, generated))
                        || Refuse("mount work is present but bindings are unavailable");
                if (!Alive(mount))
                    return !(Alive(reserved) || HasUntransferableMountWork(lord.Map, store, generated))
                        || Refuse("mount work has no live reciprocal reservation");
                object mountData = store[mount.thingIDNumber];
                Pawn rider = Read(api.Rider, mountData);
                Pawn owner = Read(api.ReservedBy, mountData);
                if (mount != reserved || owner != generated || (active == null ? rider != null : rider != generated)
                    || mount.Map != lord.Map || !mount.Spawned || mount.GetLord() != lord || mount.jobs == null)
                    return Refuse("the mount reservation is inconsistent");
                if (active != null && (!MountedJob(mount, generated) || !api.IsMounted(generated) || mount.roping?.IsRoped == true))
                    return Refuse("the active mount cannot safely change riders");
                if ((IsMountedJob(mount.CurJob) && !MountedJob(mount, generated))
                    || RiderMountWork(generated.CurJob)
                    || HasUntransferableMountWork(lord.Map, store, generated, mount))
                    return Refuse("the rider or mount has conflicting mount work");

                object newData = api.Data(figure);
                Pawn previousMount = Read(api.Mount, newData);
                Pawn previousReservation = Read(api.ReservedMount, newData);
                if (Alive(previousMount) || Alive(previousReservation))
                    return Refuse("the replacement already has a live mount reservation");
                handoff = new Handoff(api, mount, oldData, mountData, newData, active != null, previousMount, previousReservation);
                return true;
            }
            catch (Exception error)
            {
                return Refuse(error.GetBaseException().Message);
            }
        }

        private static void Bind()
        {
            if (triedBindings) return;
            triedBindings = true;
            try
            {
                Assembly assembly = Mod.assemblies.loadedAssemblies.Single(a => a.GetName().Name == "GiddyUpCore");
                links = new LinkLookup(assembly);
                api = new Bindings(assembly, links);
            }
            catch (Exception error)
            {
                Warn(error.GetBaseException().Message);
            }
        }

        private static bool Alive(Pawn pawn) => pawn is { Dead: false, Destroyed: false, Discarded: false };
        private static Pawn Read(PropertyInfo property, object data) => data == null ? null : (Pawn)property?.GetValue(data);
        private static bool IsMountedJob(Job job) => job?.def?.defName == "Mounted";
        private static bool MountedJob(Pawn mount, Pawn rider) => IsMountedJob(mount.CurJob) && mount.CurJob.targetA.Pawn == rider;
        private static bool MountWork(Job job, Pawn rider) =>
            job?.def?.defName is ("Mounted" or "WaitForRider") && job.targetA.Pawn == rider;
        private static bool RiderMountWork(Job job) => job?.def?.defName == "Mount" && job.targetA.Pawn != null;
        private static bool HasUntransferableMountWork(Map map, IDictionary store, Pawn rider, Pawn transferableMount = null)
        {
            if (transferableMount == null && rider.jobs?.AllJobs().Any(RiderMountWork) == true) return true;
            foreach (Pawn pawn in map.mapPawns.AllPawnsSpawned)
            {
                if (pawn != transferableMount && pawn.jobs?.AllJobs().Any(job => MountWork(job, rider)) == true) return true;

                object data = store?[pawn.thingIDNumber];
                if (data == null) continue;
                if (Read(links.Mount, data) == rider || Read(links.ReservedMount, data) == rider) return true;
                if (pawn != transferableMount && (Read(links.Rider, data) == rider || Read(links.ReservedBy, data) == rider))
                    return true;
            }
            return false;
        }

        private static bool Refuse(string reason)
        {
            Warn(reason);
            return false;
        }

        private static void Warn(string reason)
        {
            if (warned) return;
            warned = true;
            Log.Warning("[LivingWorld] Giddy-Up mount handoff refused: " + reason);
        }

        internal sealed class Handoff(Bindings api, Pawn mount, object oldData, object mountData, object newData,
            bool active, Pawn previousMount, Pawn previousReservation)
        {
            internal bool TryTransfer(Pawn generated, Pawn figure)
            {
                if (!generated.Spawned || !figure.Spawned || !mount.Spawned || generated.Map != figure.Map
                    || mount.Map != figure.Map || generated.GetLord() != figure.GetLord() || mount.GetLord() != figure.GetLord())
                    return Refuse("the rider, replacement and mount are no longer in the same group");
                if (active && !MountedJob(mount, generated))
                    return Refuse("the original mounted job is no longer running");

                Job originalJob = MountWork(mount.CurJob, generated) ? mount.CurJob : null;
                var queue = mount.jobs.jobQueue;
                JobQueue originalQueue = queue.Capture();
                PawnDuty mountDuty = mount.mindState?.duty;
                LocalTargetInfo oldFocus = mountDuty?.focus ?? LocalTargetInfo.Invalid;
                var oldJobTag = mount.mindState?.lastJobTag;
                bool transferred = false;
                try
                {
                    // Ordered jobs can clear the queue. Hold the original entries and their reservations until commit.
                    foreach (QueuedJob entry in originalQueue) queue.Extract(entry.job);
                    api.Dismount(generated, mount, oldData);
                    if (originalJob != null)
                        mount.jobs.EndCurrentJob(JobCondition.InterruptForced, startNewJob: false, canReturnToPool: false);

                    if (active) MountNow(figure, newData);
                    else Reserve(figure, newData);
                    if (Read(api.ReservedMount, newData) != mount || Read(api.ReservedBy, mountData) != figure
                        || Read(api.ReservedMount, oldData) != null || Read(api.Mount, oldData) != null
                        || MountWork(mount.CurJob, generated))
                        throw new InvalidOperationException("The mount reservation did not move to the replacement");
                    transferred = true;
                    return true;
                }
                catch (Exception error)
                {
                    try
                    {
                        if (active || Read(api.Mount, newData) == mount) api.Dismount(figure, mount, newData);
                        if (MountWork(mount.CurJob, figure))
                            mount.jobs.EndCurrentJob(JobCondition.InterruptForced, startNewJob: false);
                        queue.RemoveAll(mount, job => MountWork(job, figure));
                        api.Mount.SetValue(newData, previousMount);
                        api.ReservedMount.SetValue(newData, previousReservation);
                        Reserve(generated, oldData);
                        if (originalJob != null && mount.CurJob != originalJob)
                        {
                            // Restart the original job directly. Ordering it again can defer it again.
                            mount.jobs.StartJob(originalJob, JobCondition.InterruptForced, tag: oldJobTag);
                        }
                        if (active)
                        {
                            try
                            {
                                if (!MountedJob(mount, generated))
                                    throw new InvalidOperationException("The original mounted job could not restart");
                                MountNow(generated, oldData);
                            }
                            catch
                            {
                                api.Dismount(generated, mount, oldData);
                                Reserve(generated, oldData);
                                throw;
                            }
                        }
                    }
                    catch (Exception rollback)
                    {
                        Warn(rollback.GetBaseException().Message);
                    }
                    return Refuse(error.GetBaseException().Message);
                }
                finally
                {
                    if (!transferred && mount.mindState != null)
                    {
                        if (mountDuty != null) mountDuty.focus = oldFocus;
                        mount.mindState.duty = mountDuty;
                    }
                    foreach (QueuedJob entry in originalQueue)
                    {
                        if (transferred && MountWork(entry.job, generated)) entry.Cleanup(mount, canReturnToPool: true);
                        else if (!queue.Contains(entry.job)) queue.EnqueueLast(entry.job, entry.tag);
                    }
                    if (transferred && originalJob != null) JobMaker.ReturnToPool(originalJob);
                }
            }

            private void Reserve(Pawn rider, object riderData)
            {
                api.ReservedMount.SetValue(riderData, mount);
                api.ReservedBy.SetValue(mountData, rider);
            }

            private void MountNow(Pawn rider, object riderData)
            {
                api.GoMount(rider, mount);
                if (!MountedJob(mount, rider) || !api.IsMounted(rider)
                    || Read(api.Mount, riderData) != mount || Read(api.Rider, mountData) != rider
                    || Read(api.ReservedMount, riderData) != mount || Read(api.ReservedBy, mountData) != rider)
                    throw new InvalidOperationException("The ordered mounted job did not start with reciprocal links");
            }
        }

        internal sealed class LinkLookup
        {
            private readonly PropertyInfo singleton, store;
            internal readonly PropertyInfo Mount, ReservedMount, Rider, ReservedBy;

            internal LinkLookup(Assembly assembly)
            {
                Type storage = assembly.GetType("GiddyUp.ExtendedDataStorage", throwOnError: true);
                Type data = assembly.GetType("GiddyUp.ExtendedPawnData", throwOnError: true);
                singleton = storage.GetProperty("Singleton", BindingFlags.Public | BindingFlags.Static)
                    ?? throw new MissingMemberException(storage.FullName, "Singleton");
                store = storage.GetProperty("ExtendedPawnDataStore", BindingFlags.Public | BindingFlags.Instance)
                    ?? throw new MissingMemberException(storage.FullName, "ExtendedPawnDataStore");
                Mount = FindLink(data, "Mount");
                ReservedMount = FindLink(data, "ReservedMount");
                Rider = FindLink(data, "Rider");
                ReservedBy = FindLink(data, "ReservedBy");
            }

            // The normal accessor creates an entry on a miss. Inspect the store without adding data to the map's pawns.
            internal IDictionary Store => store.GetValue(singleton.GetValue(null)) as IDictionary
                ?? throw new InvalidOperationException("Giddy-Up pawn data store is unavailable");

            private static PropertyInfo FindLink(Type type, string name)
            {
                PropertyInfo property = type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
                return property?.PropertyType == typeof(Pawn) && property.GetGetMethod() != null
                    && property.GetIndexParameters().Length == 0 ? property : null;
            }
        }

        internal sealed class Bindings
        {
            private readonly Func<Pawn, object> getData;
            internal readonly Func<Thing, bool> IsMounted;
            private readonly MethodInfo dismount, goMount;
            private readonly object instant;
            internal readonly PropertyInfo Mount, ReservedMount, Rider, ReservedBy;

            internal Bindings(Assembly assembly, LinkLookup links)
            {
                Type data = assembly.GetType("GiddyUp.ExtendedPawnData", throwOnError: true);
                Type storage = assembly.GetType("GiddyUp.StorageUtility", throwOnError: true);
                Type utility = assembly.GetType("GiddyUp.MountUtility", throwOnError: true);
                Type mode = utility.GetNestedType("GiveJobMethod") ?? throw new MissingMemberException(utility.FullName, "GiveJobMethod");
                instant = Enum.Parse(mode, "Instant");
                getData = RequireMethod(storage, "GetExtendedPawnData", data, typeof(Pawn)).CreateDelegate<Func<Pawn, object>>();
                IsMounted = RequireMethod(storage, "IsMounted", typeof(bool), typeof(Thing)).CreateDelegate<Func<Thing, bool>>();
                dismount = RequireMethod(utility, "Dismount", typeof(void),
                    typeof(Pawn), typeof(Pawn), data, typeof(bool), typeof(IntVec3), typeof(bool), typeof(bool));
                goMount = RequireMethod(utility, "GoMount", typeof(ThinkResult?),
                    typeof(Pawn), typeof(Pawn), mode, typeof(ThinkResult?), typeof(Job));
                Mount = RequireWritableLink(links.Mount, data, "Mount");
                ReservedMount = RequireWritableLink(links.ReservedMount, data, "ReservedMount");
                Rider = RequireWritableLink(links.Rider, data, "Rider");
                ReservedBy = RequireWritableLink(links.ReservedBy, data, "ReservedBy");
            }

            internal object Data(Pawn pawn) => getData(pawn) ?? throw new InvalidOperationException("Missing Giddy-Up pawn data");
            internal void Dismount(Pawn rider, Pawn mount, object data) =>
                dismount.Invoke(null, new object[] { rider, mount, data, true, default(IntVec3), false, false });
            internal void GoMount(Pawn rider, Pawn mount) =>
                goMount.Invoke(null, new object[] { rider, mount, instant, null, null });

            private static MethodInfo RequireMethod(Type type, string name, Type result, params Type[] parameters)
            {
                MethodInfo method = type.GetMethod(name, BindingFlags.Public | BindingFlags.Static, null, parameters, null);
                if (method?.ReturnType != result) throw new MissingMethodException(type.FullName, name);
                return method;
            }

            private static PropertyInfo RequireWritableLink(PropertyInfo property, Type type, string name)
            {
                if (property?.GetSetMethod() == null)
                    throw new MissingMemberException(type.FullName, name);
                return property;
            }
        }
    }
}
