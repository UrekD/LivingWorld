using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// Soft integration with Combat Extended (ceteam.combatextended; specs/compat-wave-d.md decisions 2 and 3), by reflection: no reference, no XML it needs. Two parts, each
    /// with its own readiness: the ammo part (raiders' upgraded guns are loaded and carry the spare magazines CE's loadout would give them) and the strength part (CE's
    /// faction strength: a faction CE has broken sends no war band). A member missing in an active mod disables only its part, with one warning.
    /// </summary>
    public static class CeCompat
    {
        public const string PackageId = "ceteam.combatextended";
        private const string OneUseVerbName = "CombatExtended.Verb_ShootCEOneUse";

        private static bool? ammoReady, strengthReady;
        private static string ammoMissing, strengthMissing;
        private static bool warnedUse;

        private static Type ammoUserType, inventoryType, loadoutType;
        private static PropertyInfo useAmmoProp, hasMagazineProp, curMagProp, currentAmmoProp;
        private static MethodInfo updateInventory, canFit, loadWeapon, genAmmo;
        private static FieldInfo magazineCountField;

        private static MethodInfo getTracker;
        private static PropertyInfo multiplierProp, canRaidProp;
        private static Type trackerType;

        /// <summary>The mod is in the active list (case-insensitive).</summary>
        public static bool Expected => ModsConfig.IsActive(PackageId);

        /// <summary>Tests (c2): the ammo part reads as not ready.</summary>
        internal static bool TestForceNotReady;
        /// <summary>Tests (c3): loading a weapon throws.</summary>
        internal static bool TestFailLoad;

        /// <summary>The mod is active and its ammo members resolved (cached).</summary>
        public static bool AmmoReady => !TestForceNotReady && (ammoReady ??= ResolveAmmo());

        /// <summary>The mod is active and its strength members resolved (cached).</summary>
        public static bool StrengthReady => strengthReady ??= ResolveStrength();

        /// <summary>Fix R7 (settings note): the cached ammo/strength readiness — null when a part has never been
        /// resolved. Reading this never resolves a member (no discovery).</summary>
        internal static (bool? ammo, bool? strength) CachedReadiness => (ammoReady, strengthReady);

        /// <summary>The members that did not resolve (null when all did, or when the mod is not active).</summary>
        internal static string Missing
        {
            get
            {
                _ = AmmoReady;
                _ = StrengthReady;
                return ammoMissing == null && strengthMissing == null ? null : string.Join("; ", new[] { ammoMissing, strengthMissing }.Where(s => s != null));
            }
        }

        private static bool ResolveAmmo()
        {
            ammoMissing = null;
            if (!Expected) return false;
            ammoUserType = AccessTools.TypeByName("CombatExtended.CompAmmoUser");
            inventoryType = AccessTools.TypeByName("CombatExtended.CompInventory");
            loadoutType = AccessTools.TypeByName("CombatExtended.LoadoutPropertiesExtension");
            var lost = new List<string>();
            if (ammoUserType == null) lost.Add("CompAmmoUser");
            else
            {
                useAmmoProp = Prop(ammoUserType, "UseAmmo", typeof(bool), lost);
                hasMagazineProp = Prop(ammoUserType, "HasMagazine", typeof(bool), lost);
                curMagProp = Prop(ammoUserType, "CurMagCount", typeof(int), lost);
                currentAmmoProp = AccessTools.Property(ammoUserType, "CurrentAmmo");
                if (currentAmmoProp == null || !typeof(ThingDef).IsAssignableFrom(currentAmmoProp.PropertyType)) lost.Add("CompAmmoUser.CurrentAmmo");
            }
            if (inventoryType == null) lost.Add("CompInventory");
            else
            {
                updateInventory = AccessTools.DeclaredMethod(inventoryType, "UpdateInventory", Type.EmptyTypes);
                canFit = AccessTools.DeclaredMethod(inventoryType, "CanFitInInventory", new[] { typeof(Thing), typeof(int).MakeByRefType(), typeof(bool), typeof(bool) });
                if (updateInventory == null) lost.Add("CompInventory.UpdateInventory");
                if (canFit == null || canFit.ReturnType != typeof(bool)) lost.Add("CompInventory.CanFitInInventory");
            }
            if (loadoutType == null) lost.Add("LoadoutPropertiesExtension");
            else
            {
                loadWeapon = AccessTools.DeclaredMethod(loadoutType, "LoadWeaponWithRandAmmo", new[] { typeof(ThingWithComps) });
                genAmmo = inventoryType == null ? null : AccessTools.DeclaredMethod(loadoutType, "TryGenerateAmmoFor", new[] { typeof(ThingWithComps), inventoryType, typeof(int) });
                magazineCountField = AccessTools.Field(loadoutType, "primaryMagazineCount");
                if (loadWeapon == null) lost.Add("LoadoutPropertiesExtension.LoadWeaponWithRandAmmo");
                if (genAmmo == null) lost.Add("LoadoutPropertiesExtension.TryGenerateAmmoFor");
                if (magazineCountField == null || magazineCountField.FieldType != typeof(FloatRange)) lost.Add("LoadoutPropertiesExtension.primaryMagazineCount");
            }
            if (lost.Count == 0) return true;
            ammoMissing = string.Join(", ", lost);
            LWLog.Warning("Combat Extended is active but " + ammoMissing + " was not found; upgraded raiders get no ammo handling, so Living World gives them no better weapons");
            return false;
        }

        private static PropertyInfo Prop(Type t, string name, Type type, List<string> lost)
        {
            PropertyInfo p = AccessTools.Property(t, name);
            if (p == null || p.PropertyType != type) lost.Add(t.Name + "." + name);
            return p;
        }

        private static bool ResolveStrength()
        {
            strengthMissing = null;
            if (!Expected) return false;
            Type utility = AccessTools.TypeByName("CombatExtended.CE_Utility");
            trackerType = AccessTools.TypeByName("CombatExtended.FactionStrengthTracker");
            var lost = new List<string>();
            getTracker = utility == null ? null : AccessTools.DeclaredMethod(utility, "GetStrengthTracker", new[] { typeof(Faction) });
            if (getTracker == null || !getTracker.IsStatic) lost.Add("CE_Utility.GetStrengthTracker");
            if (trackerType == null) lost.Add("FactionStrengthTracker");
            else
            {
                multiplierProp = Prop(trackerType, "StrengthPointsMultiplier", typeof(float), lost);
                canRaidProp = Prop(trackerType, "CanRaid", typeof(bool), lost);
            }
            if (lost.Count == 0) return true;
            strengthMissing = string.Join(", ", lost);
            LWLog.Warning("Combat Extended is active but " + strengthMissing + " was not found; its faction strength is not applied to war bands and an embargoed faction still sends them");
            return false;
        }

        private static void WarnOnce(string what, Exception e)
        {
            if (warnedUse) return;
            warnedUse = true;
            LWLog.Warning($"Combat Extended's {what} threw, so Living World stops handling ammo for upgraded raiders' guns here: {e.GetBaseException().Message}");
        }

        private static ThingComp CompOf(ThingWithComps t, Type type)
        {
            List<ThingComp> comps = t?.AllComps;
            if (comps == null) return null;
            for (int i = 0; i < comps.Count; i++)
                if (type.IsInstanceOfType(comps[i])) return comps[i];
            return null;
        }

        private static DefModExtension LoadoutOf(Pawn p) => p?.kindDef?.modExtensions?.FirstOrDefault(e => loadoutType.IsInstanceOfType(e));

        /// <summary>The gun's ammo state: whether it uses ammo, has a magazine, how many rounds are in it, and what it holds. All empty for a gun without CE's comp.</summary>
        internal static (bool usesAmmo, bool hasMagazine, int curMag, ThingDef ammo) AmmoState(ThingWithComps gun)
        {
            if (!AmmoReady) return (false, false, 0, null);
            ThingComp comp = CompOf(gun, ammoUserType);
            if (comp == null) return (false, false, 0, null);
            return ((bool)useAmmoProp.GetValue(comp), (bool)hasMagazineProp.GetValue(comp), (int)curMagProp.GetValue(comp), currentAmmoProp.GetValue(comp) as ThingDef);
        }

        /// <summary>CE would let the pawn carry the thing (at least one of it fits the pack).</summary>
        internal static bool Fits(Pawn p, Thing t)
        {
            if (!AmmoReady) return false;
            ThingComp inv = CompOf(p, inventoryType);
            if (inv == null) return false;
            object[] args = { t, 0, false, false };
            return (bool)canFit.Invoke(inv, args);
        }

        /// <summary>
        /// Before the swap: CE loads a kind's gun with ammo only in its own generation postfix, so the new gun is loaded here the way CE does (for a kind with CE's loadout
        /// extension; without one CE does nothing for the kind). False when the load failed or left an ammo-using gun empty: the caller destroys the gun and keeps the old one.
        /// </summary>
        public static bool PrepareWeapon(Pawn p, ThingWithComps weapon)
        {
            if (!Expected || !AmmoReady) return true;
            try
            {
                DefModExtension ext = LoadoutOf(p);
                if (ext == null) return true;
                if (TestFailLoad) throw new InvalidOperationException("test seam");
                loadWeapon.Invoke(ext, new object[] { weapon });
                (bool usesAmmo, bool hasMagazine, int curMag, _) = AmmoState(weapon);
                return !(usesAmmo && hasMagazine && curMag == 0);
            }
            catch (Exception e)
            {
                WarnOnce("loadout", e);
                return false;
            }
        }

        /// <summary>After the swap: the spare magazines CE's loadout gives the primary, as far as the pack holds them (the old calibre stays as loot).</summary>
        public static void AfterWeaponSwap(Pawn p, ThingWithComps weapon)
        {
            if (!Expected || !AmmoReady) return;
            try
            {
                DefModExtension ext = LoadoutOf(p);
                ThingComp inv = CompOf(p, inventoryType);
                if (ext == null || inv == null) return;
                updateInventory.Invoke(inv, null);
                var range = (FloatRange)magazineCountField.GetValue(ext);
                genAmmo.Invoke(ext, new object[] { weapon, inv, UnityEngine.Mathf.RoundToInt(range.RandomInRange) });
            }
            catch (Exception e)
            {
                WarnOnce("ammo generation", e);
            }
        }

        private static object TrackerOf(Faction f) => f == null ? null : getTracker.Invoke(null, new object[] { f });

        /// <summary>CE has not embargoed the faction's raids. True without CE's strength part, for no faction, and when CE throws (one warning).</summary>
        public static bool CanRaid(Faction f)
        {
            if (f == null || !StrengthReady) return true;
            try
            {
                object tracker = TrackerOf(f);
                return tracker == null || (bool)canRaidProp.GetValue(tracker);
            }
            catch (Exception e)
            {
                WarnOnce("strength tracker", e);
                return true;
            }
        }

        /// <summary>CE's points multiplier for the faction (1 without CE's strength part, for no faction, and when CE throws).</summary>
        public static float StrengthMultiplier(Faction f)
        {
            if (f == null || !StrengthReady) return 1f;
            try
            {
                object tracker = TrackerOf(f);
                return tracker == null ? 1f : (float)multiplierProp.GetValue(tracker);
            }
            catch (Exception e)
            {
                WarnOnce("strength tracker", e);
                return 1f;
            }
        }

        /// <summary>CE's single-use launcher verb (its guns hold one round and consume themselves): compared by name, so no reference is needed.</summary>
        internal static bool OneUseVerb(Type verbClass) => verbClass != null && verbClass.FullName == OneUseVerbName;

        // ---- Points scope ----

        private static int keepDepth;

        /// <summary>While open, <see cref="Patch_Ce_KeepRaidPoints"/> puts back the points a raid already had when CE's postfix has scaled them (the dispatch resolves, the arrival scales).</summary>
        internal struct KeepScope : IDisposable
        {
            private readonly bool opened;
            internal KeepScope(bool open)
            {
                opened = open;
                if (open) keepDepth++;
            }

            public void Dispose()
            {
                if (opened) keepDepth--;
            }
        }

        internal static KeepScope KeepPoints() => new KeepScope(Expected);

        internal static bool Keeping => keepDepth > 0;

        // ---- Tests ----

        /// <summary>Tests: registers a strength record of the given value for the faction (a day long); Dispose removes it and resets CE's two expiry caches.</summary>
        internal static IDisposable TestStrengthRecord(Faction f, float value)
        {
            if (!StrengthReady) throw new InvalidOperationException("CE's strength part is not ready");
            object tracker = TrackerOf(f);
            if (tracker == null) throw new InvalidOperationException("CE tracks no strength for " + f?.Name);
            Type recordType = trackerType.GetNestedType("FactionRecordType", BindingFlags.NonPublic | BindingFlags.Public);
            MethodInfo register = AccessTools.Method(trackerType, "Register", new[] { recordType, typeof(float), typeof(int) });
            FieldInfo records = AccessTools.Field(trackerType, "records");
            if (recordType == null || register == null || records == null) throw new InvalidOperationException("CE's strength record members were not found");
            var list = (IList)records.GetValue(tracker);
            int before = list.Count;
            register.Invoke(tracker, new[] { Enum.ToObject(recordType, 0), value, 60000 });
            return new RecordScope(tracker, list, before);
        }

        private sealed class RecordScope : IDisposable
        {
            private readonly object tracker;
            private readonly IList list;
            private readonly int count;

            public RecordScope(object tracker, IList list, int count)
            {
                this.tracker = tracker;
                this.list = list;
                this.count = count;
            }

            public void Dispose()
            {
                while (list.Count > count) list.RemoveAt(list.Count - 1);
                AccessTools.Field(trackerType, "_strengthMulExpireAt").SetValue(tracker, -1);
                AccessTools.Field(trackerType, "_explanationExpireAt").SetValue(tracker, -1);
            }
        }
    }

    /// <summary>
    /// CE scales a raid's points by the faction's strength in a postfix of <c>ResolveRaidPoints</c>. The war band's dispatch resolves the points of a raid it carries later, and
    /// the arrival resolves them again through the same patched method: a raid with points already (a vendetta's, a truce retry's) would be scaled twice. Inside
    /// <see cref="CeCompat.KeepPoints"/> the points the raid had are put back after CE's postfix, so the arrival scales once. Only while CE is active.
    /// </summary>
    [HarmonyPatch(typeof(IncidentWorker_RaidEnemy), "ResolveRaidPoints")]
    public static class Patch_Ce_KeepRaidPoints
    {
        static bool Prepare() => CeCompat.Expected;

        static void Prefix(IncidentParms parms, out float __state) => __state = CeCompat.Keeping && parms.points > 0f ? parms.points : 0f;

        [HarmonyPriority(Priority.Last)]
        [HarmonyAfter("CombatExtended.HarmonyCE")]
        static void Postfix(IncidentParms parms, float __state)
        {
            if (__state > 0f) parms.points = __state;
        }
    }
}
