using System;
using System.Collections.Generic;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// A town's mix of peoples or faiths: two parallel lists on the comp (keys and shares summing to 1), a handful of entries. Keys are plain strings
    /// (an ideoligion's load id, a xenotype's defName), so a mix survives the loss of what it names and nothing of ours lives inside a vanilla
    /// object. Everything here works in place on the lists; callers own the allocation. No RNG except <see cref="Sample"/>.
    /// </summary>
    public static class TownMix
    {
        private const float Eps = 1e-6f;

        public static int IndexOf(List<string> keys, string key)
        {
            if (keys == null) return -1;
            for (int i = 0; i < keys.Count; i++)
                if (keys[i] == key) return i;
            return -1;
        }

        public static float Get(List<string> keys, List<float> shares, string key)
        {
            int i = IndexOf(keys, key);
            return i < 0 || shares == null || i >= shares.Count ? 0f : shares[i];
        }

        /// <summary>The key gains <paramref name="amount"/> of the whole (up to all of it); the other entries shrink in proportion so the shares still sum to 1.</summary>
        public static void Add(ref List<string> keys, ref List<float> shares, string key, float amount)
        {
            if (!(amount > 0f) || key == null) return;
            keys ??= new List<string>(4);
            shares ??= new List<float>(4);
            int at = IndexOf(keys, key);
            float old = at < 0 ? 0f : shares[at], others = 0f;
            for (int i = 0; i < keys.Count; i++)
                if (i != at) others += shares[i];
            float now = Math.Min(1f, old + amount);
            if (others <= Eps) now = 1f;
            float scale = others <= Eps ? 0f : (1f - now) / others;
            for (int i = 0; i < keys.Count; i++)
                if (i != at) shares[i] *= scale;
            if (at < 0)
            {
                keys.Add(key);
                shares.Add(now);
            }
            else shares[at] = now;
        }

        /// <summary>A fraction of one key's share goes to another (a sect takes most of its parent faith's believers).</summary>
        public static void Move(List<string> keys, List<float> shares, string from, string to, float fraction)
        {
            int f = IndexOf(keys, from);
            if (f < 0 || fraction <= 0f || from == to) return;
            float moved = shares[f] * Math.Min(1f, fraction);
            shares[f] -= moved;
            int t = IndexOf(keys, to);
            if (t < 0)
            {
                keys.Add(to);
                shares.Add(moved);
            }
            else shares[t] += moved;
        }

        /// <summary>
        /// Drops entries that are not valid (null predicate: all are) or empty, orders the rest by share (largest first, the earlier one on a tie), keeps the
        /// largest and then those of at least <paramref name="minShare"/>, at most <paramref name="maxEntries"/>, and gives what is left over to the largest
        /// so the shares sum to 1. Nothing valid left: both lists end empty. <paramref name="kept"/> stays whatever its share and takes none of the places.
        /// </summary>
        public static void Normalize(List<string> keys, List<float> shares, float minShare, int maxEntries, Func<string, bool> valid, string kept = null)
        {
            for (int i = keys.Count - 1; i >= 0; i--)
                if (float.IsNaN(shares[i]) || shares[i] <= 0f || keys[i] == null || (valid != null && !valid(keys[i]))) Remove(keys, shares, i);
            if (keys.Count == 0) return;
            for (int i = 1; i < keys.Count; i++)
            {
                // Insertion sort over a handful of entries: stable, no allocation.
                string k = keys[i];
                float s = shares[i];
                int j = i - 1;
                while (j >= 0 && shares[j] < s)
                {
                    keys[j + 1] = keys[j];
                    shares[j + 1] = shares[j];
                    j--;
                }
                keys[j + 1] = k;
                shares[j + 1] = s;
            }
            int taken = keys[0] == kept ? 0 : 1;
            for (int i = 1; i < keys.Count;)
            {
                bool own = keys[i] == kept;
                if (!own && (taken >= Math.Max(1, maxEntries) || !(shares[i] >= minShare)))
                {
                    Remove(keys, shares, i);
                    continue;
                }
                if (!own) taken++;
                i++;
            }
            float sum = 0f;
            for (int i = 0; i < shares.Count; i++) sum += shares[i];
            if (sum < 1f) shares[0] += 1f - sum;
            else if (sum > 1f + Eps)
                for (int i = 0; i < shares.Count; i++) shares[i] /= sum;
        }

        private static void Remove(List<string> keys, List<float> shares, int i)
        {
            keys.RemoveAt(i);
            shares.RemoveAt(i);
        }

        /// <summary>The largest share (the earlier entry on a tie); false for an empty mix.</summary>
        public static bool Dominant(List<string> keys, List<float> shares, out string key, out float share)
        {
            key = null;
            share = 0f;
            if (keys == null || shares == null) return false;
            for (int i = 0; i < keys.Count && i < shares.Count; i++)
                if (key == null || shares[i] > share)
                {
                    key = keys[i];
                    share = shares[i];
                }
            return key != null;
        }

        /// <summary>A weighted pick among the keys <paramref name="allowed"/> accepts (draws one random number); null when none has weight.</summary>
        public static string Sample(List<string> keys, List<float> shares, Predicate<string> allowed)
        {
            if (keys == null || shares == null) return null;
            float total = 0f;
            for (int i = 0; i < keys.Count; i++)
                if (shares[i] > 0f && (allowed == null || allowed(keys[i]))) total += shares[i];
            if (total <= 0f) return null;
            float roll = Rand.Value * total;
            string pick = null;
            for (int i = 0; i < keys.Count; i++)
            {
                if (shares[i] <= 0f || (allowed != null && !allowed(keys[i]))) continue;
                pick = keys[i];
                roll -= shares[i];
                if (roll < 0f) break;
            }
            return pick;
        }

        /// <summary>The target becomes a copy of the other mix (null: no mix).</summary>
        public static void CopyFrom(ref List<string> keys, ref List<float> shares, List<string> otherKeys, List<float> otherShares)
        {
            if (otherKeys == null || otherShares == null)
            {
                keys = null;
                shares = null;
                return;
            }
            keys = new List<string>(otherKeys);
            shares = new List<float>(otherShares);
        }

        /// <summary>The target becomes (1 − weight) of itself and weight of the other mix; the result may hold more entries than a town keeps (normalise after).</summary>
        public static void Blend(ref List<string> keys, ref List<float> shares, List<string> otherKeys, List<float> otherShares, float weight)
        {
            if (otherKeys == null || otherShares == null || weight <= 0f) return;
            weight = Math.Min(1f, weight);
            if (keys == null || shares == null || keys.Count == 0)
            {
                CopyFrom(ref keys, ref shares, otherKeys, otherShares);
                return;
            }
            for (int i = 0; i < shares.Count; i++) shares[i] *= 1f - weight;
            for (int i = 0; i < otherKeys.Count; i++)
            {
                int at = IndexOf(keys, otherKeys[i]);
                if (at < 0)
                {
                    keys.Add(otherKeys[i]);
                    shares.Add(otherShares[i] * weight);
                }
                else shares[at] += otherShares[i] * weight;
            }
        }
    }
}
