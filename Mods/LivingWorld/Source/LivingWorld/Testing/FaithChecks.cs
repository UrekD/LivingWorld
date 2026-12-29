using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>
    /// Plan "faiths" (D1, D2, Ideology): the faith map. Seed, trade, diffusion (with its cap and the pace), conquest, settlers, pair drift, unrest, what a
    /// faith fits, the faiths overlay's picture and hysteresis, the mix helper, and the save/load round trip; faith at the colony (minor faiths, the town
    /// scope, the faiths of pawns generated for a town and on its map). Plan "faithsremoval" makes the saves for the removal check. Every case works on a copy of the state it
    /// touches (or on a disposable town) and puts it back. With the gate off (no Ideology, the setting off, classic mode) the plan only logs that
    /// it is skipped: that the part is inert is <see cref="DlcInertChecks"/>'s job. <c>LIVINGWORLD_IDEO_CLASSIC=1</c> starts the game in classic mode
    /// (<c>AutoTest.StartGame</c> makes the choice vanilla's ideoligion page does).
    /// </summary>
    public static class FaithChecks
    {
        private const string Tag = "[LivingWorld:test] faiths: ";
        private const float Eps = 1e-4f;

        private static string snapshot;
        private static (int faction, int ideo, string key)? planted;
        private static int naturalMinorFactions;
        private static readonly List<string> problems = new List<string>();

        public static void Register()
        {
            // The saves of the removal check (tools/removal-check.sh) come from a plan of their own.
            if (AutoTest.Plan == "faithsremoval") AutoTest.Checks.Add(RemovalSaves);
            if (AutoTest.Plan != "faiths") return;
            // First of every BeforeSave hook (AutoTest runs the list in order): WorldChecks' snapshot of its own round trip is taken after the plant, so both sides of
            // its comparison carry it (its AfterReload hook runs before ours, which unplants). The halfway save on disk keeps the planted marked minor: a later load
            // run continues from a world in which a faction holds a faith the colony does not, marked as colony-held. That is harmless: the first daily step takes
            // the mark off and the usual rule applies, and plan "load" skips the absolute data checks.
            AutoTest.BeforeSave.Insert(0, () =>
            {
                // Counted before the plant, so the round-trip line shows whether the history gave any faction minors of ours.
                naturalMinorFactions = Dlc.Faiths ? AddedMinorFactions() : 0;
                planted = Dlc.Faiths ? PlantMarkedMinor() : null;
                snapshot = Dlc.Faiths ? StateHash() : null;
            });
            // Compared the moment the saved game is back (the run goes on after it), after WorldChecks' own comparison, which still sees the plant.
            AutoTest.AfterReload.Add(() =>
            {
                if (snapshot == null) return;
                string after = StateHash();
                Expect(problems, "round trip", after == snapshot, $"the faith state changed over the save and load: before {snapshot}, after {after}");
                // How many factions held minor faiths we added before the plant: with none, only the plant exercised that half of the hash, and the line says so.
                int withMinors = naturalMinorFactions;
                Log.Message(Tag + $"round trip: faiths {snapshot} → {after} ({withMinors} factions with minor faiths we added before the colony-held one was planted{(withMinors == 0 ? ", so history gave none" : "")})");
                CheckAndUnplantMarkedMinor();
            });
            AutoTest.Checks.Add(Controlled);
        }

        /// <summary>
        /// For the round trip of the colony-held mark: a minor we added that the colony holds is put into a faction's lists just before the save, so the hash covers it
        /// (and the reload must bring the mark back). The data only: no step runs in between, and <see cref="CheckAndUnplantMarkedMinor"/> takes it out again.
        /// </summary>
        private static (int faction, int ideo, string key)? PlantMarkedMinor()
        {
            LivingWorldComponent c = LivingWorldComponent.Instance;
            if (c == null) return null;
            MinorFixture fx = MinorFixtures(c, roomLeft: true).FirstOrDefault();
            if (fx == null)
            {
                Log.Message(Tag + "round trip: no faction below the maximum of minor faiths can take a faith up, the colony-held mark is not exercised");
                return null;
            }
            Ideo fi = fx.candidates[0];
            string key = Faiths.KeyOf(fi);
            fx.fs.faction.ideos.IdeosMinorListForReading.Add(fi);
            fx.fs.addedMinors.Add(key);
            fx.fs.colonyHeldMinors.Add(key);
            return (fx.fs.faction.loadID, fi.id, key);
        }

        private static void CheckAndUnplantMarkedMinor()
        {
            if (planted is not { } p) return;
            planted = null;
            LivingWorldComponent c = LivingWorldComponent.Instance;
            Faction f = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(x => x.loadID == p.faction);
            FactionState fs = c?.ExistingStateFor(f);
            Ideo fi = Find.IdeoManager.IdeosListForReading.FirstOrDefault(i => i.id == p.ideo);
            if (fs == null || fi == null)
            {
                Expect(problems, "round trip", false, $"the faction {p.faction} or the faith {p.ideo} of the colony-held mark is gone after the reload");
                return;
            }
            Expect(problems, "round trip", fs.addedMinors.Contains(p.key) && fs.colonyHeldMinors.Contains(p.key) && f.ideos.IdeosMinorListForReading.Contains(fi),
                $"{f.Name}: the colony-held mark of {fi.name} did not survive the save and load (ours [{string.Join(",", fs.addedMinors)}], marked [{string.Join(",", fs.colonyHeldMinors)}])");
            f.ideos.IdeosMinorListForReading.Remove(fi);
            fs.addedMinors.Remove(p.key);
            fs.colonyHeldMinors.Remove(p.key);
            fs.minorDropStreak.Remove(p.key);
        }

        public static IEnumerable<string> Controlled()
        {
            var bad = new List<string>(problems);
            LivingWorldComponent c = LivingWorldComponent.Instance;
            if (c == null || Environment.GetEnvironmentVariable("LIVINGWORLD_TEST_NOSIM") == "1") return bad;
            if (!Dlc.Faiths)
            {
                Log.Message(Tag + $"skipped: the faith part is off (Ideology {(ModsConfig.IdeologyActive ? "active" : "absent")}, classic mode {Find.IdeoManager?.classicMode}, setting {LivingWorldMod.Settings.faiths}); " +
                            $"{c.activeSettlements.Count(s => s.faithKeys != null)} towns carry a mix");
                return bad;
            }
            Guard(bad, "mix helper", () => MixHelper(bad));
            Guard(bad, "seed", () => Seed(bad, c));
            Guard(bad, "seed from scratch", () => SeedFromScratch(bad, c));
            Guard(bad, "trade", () => Trade(bad, c));
            Guard(bad, "trade (own faith)", () => TradeOwnFaith(bad, c));
            Guard(bad, "diffusion", () => Diffusion(bad, c));
            Guard(bad, "conquest", () => Conquest(bad, c));
            Guard(bad, "tributary capture", () => TributaryCapture(bad, c));
            Guard(bad, "settlers", () => Settlers(bad, c));
            Guard(bad, "majority", () => Majority(bad, c));
            Guard(bad, "removal queue", () => RemovalQueue(bad, c));
            Guard(bad, "pair drift", () => PairDrift(bad, c));
            Guard(bad, "pair drift (re-centred)", () => PairDriftCentred(bad, c));
            Guard(bad, "unrest", () => Unrest(bad, c));
            Guard(bad, "fits", () => Fits(bad));
            Guard(bad, "overlay", () => Overlay(bad, c));
            Guard(bad, "texts", () => Texts(bad, c));
            Guard(bad, "minors", () => Minors(bad, c));
            Guard(bad, "town scope", () => Scope(bad, c));
            Guard(bad, "town generation", () => TownGeneration(bad, c));
            Guard(bad, "town map generation", () => TownMapGeneration(bad, c));
            Guard(bad, "ideos", () => IdeoLists(bad));
            return bad;
        }

        /// <summary>One case failing (even by exception) must not stop the others.</summary>
        private static void Guard(List<string> bad, string name, Action test)
        {
            try
            {
                test();
            }
            catch (Exception e)
            {
                bad.Add($"faiths ({name}): {e.GetType().Name}: {e.Message}");
            }
        }

        private static bool Near(float a, float b, float tolerance) => Math.Abs(a - b) <= tolerance;

        private static void Expect(List<string> bad, string group, bool ok, string message)
        {
            if (!ok) bad.Add($"faiths ({group}): {message}");
        }

        // ---- The helper ----

        /// <summary>TownMix on its own: Add renormalises, Move, Normalize (dust, the K largest, the remainder to the largest), Dominant, Sample, Blend.</summary>
        private static void MixHelper(List<string> bad)
        {
            const string g = "mix helper";
            List<string> keys = null;
            List<float> shares = null;
            TownMix.Add(ref keys, ref shares, "A", 0.3f);
            Expect(bad, g, keys.Count == 1 && Near(shares[0], 1f, Eps), "the first key of an empty mix does not take all of it");
            keys = new List<string> { "A", "B" };
            shares = new List<float> { 0.8f, 0.2f };
            TownMix.Add(ref keys, ref shares, "B", 0.2f);
            Expect(bad, g, Near(shares[1], 0.4f, Eps) && Near(shares[0], 0.6f, Eps), $"adding 0.2 to B of 80/20 gives {shares[0]:F3}/{shares[1]:F3}, not 0.6/0.4");
            TownMix.Add(ref keys, ref shares, "C", 0.1f);
            Expect(bad, g, keys.Count == 3 && Near(shares.Sum(), 1f, Eps) && Near(TownMix.Get(keys, shares, "C"), 0.1f, Eps), "a new key does not enter at its amount with the sum kept at 1");
            TownMix.Add(ref keys, ref shares, "A", 5f);
            Expect(bad, g, Near(TownMix.Get(keys, shares, "A"), 1f, Eps) && Near(shares.Sum(), 1f, Eps), "adding more than the rest does not stop at 1");
            keys = new List<string> { "A", "B" };
            shares = new List<float> { 0.75f, 0.25f };
            TownMix.Move(keys, shares, "A", "S", 0.8f);
            Expect(bad, g, keys.Count == 3 && Near(TownMix.Get(keys, shares, "S"), 0.6f, Eps) && Near(TownMix.Get(keys, shares, "A"), 0.15f, Eps) && Near(shares.Sum(), 1f, Eps), "Move of 0.8 of A to S is not 0.15 / 0.25 / 0.6");
            // Normalize: dust below the minimum goes, the largest stays whatever its size, at most K, what is left over goes to the largest, order by share.
            keys = new List<string> { "D", "A", "B", "C", "X" };
            shares = new List<float> { 0.02f, 0.4f, 0.3f, 0.2f, 0.08f };
            TownMix.Normalize(keys, shares, 0.03f, 3, key => key != "X");
            Expect(bad, g, keys.SequenceEqual(new[] { "A", "B", "C" }), $"Normalize left [{string.Join(",", keys)}], expected A,B,C (dust and the invalid key gone, three kept)");
            Expect(bad, g, Near(shares.Sum(), 1f, Eps) && Near(shares[0], 0.5f, Eps), $"Normalize did not give the remainder to the largest ({string.Join(",", shares.Select(x => x.ToString("F2")))})");
            keys = new List<string> { "A", "B" };
            shares = new List<float> { 0.01f, 0.01f };
            TownMix.Normalize(keys, shares, 0.03f, 3, null);
            Expect(bad, g, keys.Count == 1 && keys[0] == "A" && Near(shares[0], 1f, Eps), "Normalize of two tiny shares does not keep the first as the whole");
            // A kept key takes no place from the others, wherever it stands, and gives none to a fourth.
            foreach ((string kept, string expected) in new[] { ("E", "A,B,C,E"), ("B", "A,B,C,D"), ("A", "A,B,C,D"), ("Z", "A,B,C"), (null, "A,B,C") })
            {
                keys = new List<string> { "A", "B", "C", "D", "E" };
                shares = new List<float> { 0.4f, 0.3f, 0.2f, 0.09f, 0.01f };
                TownMix.Normalize(keys, shares, 0.03f, 3, null, kept);
                Expect(bad, g, string.Join(",", keys) == expected && Near(shares.Sum(), 1f, Eps), $"Normalize that keeps {kept ?? "nothing"} left [{string.Join(",", keys)}], expected {expected}");
            }
            keys = new List<string> { "A" };
            shares = new List<float> { 1f };
            TownMix.Normalize(keys, shares, 0.03f, 3, key => false);
            Expect(bad, g, keys.Count == 0 && shares.Count == 0, "Normalize with nothing valid does not empty the lists");
            keys = new List<string> { "A", "B" };
            shares = new List<float> { 0.5f, 0.5f };
            Expect(bad, g, TownMix.Dominant(keys, shares, out string top, out float topShare) && top == "A" && Near(topShare, 0.5f, Eps), "Dominant of a tie is not the earlier entry");
            Expect(bad, g, !TownMix.Dominant(new List<string>(), new List<float>(), out _, out _), "Dominant of an empty mix is true");
            // Sample: only the allowed keys, and null with none; the roll is seeded.
            keys = new List<string> { "A", "B", "C" };
            shares = new List<float> { 0.5f, 0.3f, 0.2f };
            Rand.PushState(7);
            try
            {
                int a = 0, b = 0, other = 0;
                for (int i = 0; i < 200; i++)
                {
                    string pick = TownMix.Sample(keys, shares, k => k != "C");
                    if (pick == "A") a++;
                    else if (pick == "B") b++;
                    else other++;
                }
                Expect(bad, g, other == 0 && a > b && b > 30, $"Sample over A,B (5:3) gave {a}/{b}/{other}");
                Expect(bad, g, TownMix.Sample(keys, shares, k => false) == null && TownMix.Sample(null, null, null) == null, "Sample with nothing allowed is not null");
            }
            finally
            {
                Rand.PopState();
            }
            // Blend and copy.
            List<string> bk = new List<string> { "A", "B" };
            List<float> bs = new List<float> { 0.5f, 0.5f };
            TownMix.Blend(ref bk, ref bs, new List<string> { "B", "C" }, new List<float> { 0.5f, 0.5f }, 0.5f);
            Expect(bad, g, bk.Count == 3 && Near(TownMix.Get(bk, bs, "A"), 0.25f, Eps) && Near(TownMix.Get(bk, bs, "B"), 0.5f, Eps) && Near(TownMix.Get(bk, bs, "C"), 0.25f, Eps), "Blend of A/B with B/C at 0.5 is not 0.25/0.5/0.25");
            List<string> ck = null;
            List<float> cs = null;
            TownMix.CopyFrom(ref ck, ref cs, bk, bs);
            ck[0] = "Z";
            Expect(bad, g, bk[0] != "Z" && ck.Count == bk.Count, "CopyFrom shares its lists with the source");
        }

        // ---- Seed ----

        /// <summary>After the history (or on day one) every town of an owner with a faith has a valid mix; with no history it is the owner's faith alone.</summary>
        private static void Seed(List<string> bad, LivingWorldComponent c)
        {
            const string g = "seed";
            int towns = 0, withMix = 0, ownerOnly = 0, unresolved = 0, tooMany = 0;
            foreach (CompSettlementLife s in c.activeSettlements)
            {
                Ideo p = Faiths.OwnerFaith(s);
                if (p == null) continue;
                towns++;
                if (s.faithKeys == null) continue;
                withMix++;
                Expect(bad, g, s.faithShares != null && s.faithShares.Count == s.faithKeys.Count, $"{s.Settlement.LabelCap}: keys and shares differ in length");
                float sum = s.faithShares.Sum();
                Expect(bad, g, Near(sum, 1f, 1e-3f) && s.faithShares.All(x => x >= 0f && x <= 1f + Eps), $"{s.Settlement.LabelCap}: shares sum to {sum:F4} or leave 0..1");
                Expect(bad, g, s.faithKeys.Distinct().Count() == s.faithKeys.Count, $"{s.Settlement.LabelCap}: a faith appears twice");
                if (s.faithKeys.Count > Tuning.T.faithMaxPerTown + 2) tooMany++;
                foreach (string key in s.faithKeys)
                    if (Faiths.Resolve(key) == null) unresolved++;
                if (TownMix.Get(s.faithKeys, s.faithShares, Faiths.KeyOf(p)) >= 0.99f) ownerOnly++;
            }
            Log.Message(Tag + $"seed: {withMix} of {towns} towns have a mix, {ownerOnly} of them the owner's faith alone, {unresolved} keys without an ideo");
            Expect(bad, g, towns - withMix <= 2, $"{towns - withMix} of {towns} towns have no mix (only towns founded in the last few days may lack one)");
            Expect(bad, g, tooMany == 0, $"{tooMany} towns hold more faiths than the step keeps plus the ones trade added since");
            // The helper that makes a mix gives the owner's faith alone.
            CompSettlementLife probe = c.activeSettlements.FirstOrDefault(s => Faiths.OwnerFaith(s) != null);
            if (probe != null)
            {
                (List<string> keys, List<float> shares, string majority) = (probe.faithKeys, probe.faithShares, probe.faithMajority);
                try
                {
                    probe.faithKeys = null;
                    probe.faithShares = null;
                    Expect(bad, g, Faiths.EnsureMix(probe) && probe.faithKeys.Count == 1 && Near(probe.faithShares[0], 1f, Eps) && probe.faithKeys[0] == Faiths.KeyOf(Faiths.OwnerFaith(probe)), "a town with no mix is not seeded with its owner's faith alone");
                    probe.faithKeys = new List<string> { "Ideo_999999" };
                    probe.faithShares = new List<float> { 1f };
                    Expect(bad, g, Faiths.EnsureMix(probe) && probe.faithKeys.Count == 1 && probe.faithKeys[0] == Faiths.KeyOf(Faiths.OwnerFaith(probe)), "a mix of no existing faith is not seeded afresh");
                }
                finally
                {
                    (probe.faithKeys, probe.faithShares, probe.faithMajority) = (keys, shares, majority);
                }
            }
        }

        /// <summary>
        /// With every town's mix wiped, one daily step for every town seeds each with its owner's faith. That faith still holds all but what the neighbours
        /// that stepped before carried in (at most one capped step of it): the same-day order is the only thing separating this from the spec's "owner's
        /// primary ≥ 0.99 on day 1", which the staggered steps of a real first day mostly meet. Everything is put back.
        /// </summary>
        private static void SeedFromScratch(List<string> bad, LivingWorldComponent c)
        {
            const string g = "seed from scratch";
            var towns = c.activeSettlements.ToList();
            var savedTowns = towns.Select(s => (s, s.faithKeys, s.faithShares, s.faithMajority, s.faithTradeUsed)).ToList();
            var savedFactions = c.factionStates.Select(fs => (fs, fs.faithKeys == null ? null : new List<string>(fs.faithKeys), fs.faithShares == null ? null : new List<float>(fs.faithShares))).ToList();
            int steps = Faiths.StatTownSteps, rooted = Faiths.StatTookRoot, lastId = LastEntryId(c);
            bool all = Faiths.TestStepAll;
            try
            {
                foreach (CompSettlementLife s in towns)
                {
                    s.faithKeys = null;
                    s.faithShares = null;
                    s.faithMajority = null;
                }
                Faiths.TestStepAll = true;
                Faiths.DailyStep(c, 1f);
                int seeded = 0, withFaith = 0;
                foreach (CompSettlementLife s in towns)
                {
                    Ideo p = Faiths.OwnerFaith(s);
                    if (p == null) continue;
                    withFaith++;
                    float own = TownMix.Get(s.faithKeys, s.faithShares, Faiths.KeyOf(p));
                    Expect(bad, g, s.faithKeys != null && own >= 1f - Tuning.T.faithDiffuseCap - Eps && Faiths.Dominant(s, out Ideo d, out _) && d == p, $"{s.Settlement.LabelCap} was seeded with {own:P1} of its owner's faith {p.name}");
                    if (own >= 0.99f) seeded++;
                }
                Log.Message(Tag + $"seed from scratch: {withFaith} towns, {seeded} with at least 99 % of the owner's faith after one step of everyone");
            }
            finally
            {
                Faiths.TestStepAll = all;
                foreach ((CompSettlementLife s, List<string> keys, List<float> shares, string majority, float used) in savedTowns)
                    (s.faithKeys, s.faithShares, s.faithMajority, s.faithTradeUsed) = (keys, shares, majority, used);
                foreach ((FactionState fs, List<string> keys, List<float> shares) in savedFactions)
                    (fs.faithKeys, fs.faithShares) = (keys, shares);
                Faiths.StatTownSteps = steps;
                Faiths.StatTookRoot = rooted;
                RemoveChronicleAfter(c, lastId);
            }
        }

        // ---- Trade ----

        private static void Trade(List<string> bad, LivingWorldComponent c)
        {
            const string g = "trade";
            CompSettlementLife seller = null, buyer = null;
            foreach (CompSettlementLife s in c.activeSettlements)
            {
                if (!Faiths.Dominant(s, out Ideo d, out float share) || share < 0.4f || d.hidden) continue;
                foreach (CompSettlementLife b in c.activeSettlements)
                {
                    Ideo pb = Faiths.OwnerFaith(b);
                    if (b == s || pb == null || pb == d || b.faithKeys == null || TownMix.Get(b.faithKeys, b.faithShares, Faiths.KeyOf(d)) >= 0.9f) continue;
                    seller = s;
                    buyer = b;
                    break;
                }
                if (buyer != null) break;
            }
            if (seller == null)
            {
                Log.Message(Tag + "trade: no two towns of different faiths, skipped");
                return;
            }
            Faiths.Dominant(seller, out Ideo faith, out float sellerShare);
            string key = Faiths.KeyOf(faith);
            Ideo buyerFaith = Faiths.OwnerFaith(buyer);
            LivingWorldTuningDef t = Tuning.T;
            RoadState st = c.roadState;
            var trafficBefore = new Dictionary<long, float>(st.traffic);
            float maxBefore = Roads.StatMaxTraffic, stockBefore = buyer.stock[0], tradeBefore = buyer.recentTrade;
            float importBefore = buyer.importsDaily != null && buyer.importsDaily.Length > 0 ? buyer.importsDaily[0] : 0f;
            List<(PairValue link, float value)> linksBefore = c.tradeLinks.Select(l => (l, l.value)).ToList();
            (List<string> keys, List<float> shares, string majority, float used) = (buyer.faithKeys, buyer.faithShares, buyer.faithMajority, buyer.faithTradeUsed);
            int lastId = LastEntryId(c), rooted = Faiths.StatTookRoot;
            try
            {
                buyer.faithKeys = new List<string>(keys);
                buyer.faithShares = new List<float>(shares);
                buyer.faithTradeUsed = 0f;
                float before = TownMix.Get(buyer.faithKeys, buyer.faithShares, key);
                // A delivery half the size of the town's people times 1.5: the size factor is 0.5.
                float amount = buyer.population * 0.75f;
                float one = t.faithTrade * 0.5f * sellerShare * Faiths.Spread(faith) / Faiths.Intolerance(buyerFaith);
                for (int i = 0; i < 10; i++) Trade_Deliver(c, seller, buyer, amount);
                float after10 = TownMix.Get(buyer.faithKeys, buyer.faithShares, key);
                float want10 = Mathf.Min(t.faithTradeCap, 10f * one);
                Expect(bad, g, Near(after10 - before, want10, Mathf.Max(Eps, 0.1f * want10)), $"10 deliveries from {seller.Settlement.LabelCap} gave {after10 - before:F4} of {faith.name}, expected {want10:F4} (one delivery {one:F5}, cap {t.faithTradeCap})");
                for (int i = 0; i < 40; i++) Trade_Deliver(c, seller, buyer, amount);
                float after = TownMix.Get(buyer.faithKeys, buyer.faithShares, key);
                float want = Mathf.Min(t.faithTradeCap, 50f * one);
                Expect(bad, g, after - before <= t.faithTradeCap + Eps && Near(after - before, want, Eps), $"50 deliveries gave {after - before:F4}, the cap per step is {t.faithTradeCap} (expected {want:F4})");
                Expect(bad, g, after <= 1f + Eps && Near(buyer.faithShares.Sum(), 1f, Eps) && buyer.faithKeys.Count <= t.faithMaxPerTown + 1, $"after the deliveries the mix is not a mix: sum {buyer.faithShares.Sum():F4}, {buyer.faithKeys.Count} faiths");
                // A step opens the window again.
                Faiths.TestTownStep(c, buyer, 1f);
                Expect(bad, g, buyer.faithTradeUsed == 0f, "a faith step did not reset the trade the town took in");
                // Goods from nowhere carry no faith; a faith that is already almost the whole town's does not move.
                buyer.faithTradeUsed = 0f;
                buyer.faithKeys = new List<string>(keys);
                buyer.faithShares = new List<float>(shares);
                float b0 = TownMix.Get(buyer.faithKeys, buyer.faithShares, key);
                Faiths.Notify_Delivery(null, buyer, amount);
                Expect(bad, g, Near(TownMix.Get(buyer.faithKeys, buyer.faithShares, key), b0, 1e-7f) && buyer.faithTradeUsed == 0f, "goods from nowhere changed the mix");
                Log.Message(Tag + $"trade: {seller.Settlement.LabelCap} ({faith.name} {sellerShare:P0}) → {buyer.Settlement.LabelCap}: {before:P1} → {after:P1} after 50 deliveries (cap {t.faithTradeCap}, per delivery {one:F5})");
            }
            finally
            {
                (buyer.faithKeys, buyer.faithShares, buyer.faithMajority, buyer.faithTradeUsed) = (keys, shares, majority, used);
                Faiths.StatTookRoot = rooted;
                RemoveChronicleAfter(c, lastId);
                buyer.stock[0] = stockBefore;
                buyer.recentTrade = tradeBefore;
                if (buyer.importsDaily != null && buyer.importsDaily.Length > 0) buyer.importsDaily[0] = importBefore;
                c.tradeLinks.Clear();
                foreach ((PairValue link, float value) in linksBefore)
                {
                    link.value = value;
                    c.tradeLinks.Add(link);
                }
                st.traffic.Clear();
                foreach (KeyValuePair<long, float> kv in trafficBefore) st.traffic[kv.Key] = kv.Value;
                Roads.StatMaxTraffic = maxBefore;
            }
        }

        /// <summary>A delivery that carries the buyer's own owner's faith is not slowed by that owner's intolerance (only other faiths are).</summary>
        private static void TradeOwnFaith(List<string> bad, LivingWorldComponent c)
        {
            const string g = "trade (own faith)";
            CompSettlementLife seller = null, buyer = null;
            Ideo faith = null, other = null;
            float sellerShare = 0f;
            foreach (CompSettlementLife s in c.activeSettlements)
            {
                if (!Faiths.Dominant(s, out Ideo d, out float share) || share < 0.4f || d.hidden) continue;
                CompSettlementLife b = c.activeSettlements.FirstOrDefault(x => x != s && x.Active && Faiths.OwnerFaith(x) == d);
                Ideo y = Find.IdeoManager.IdeosListForReading.FirstOrDefault(i => i != d && !i.hidden && Faiths.Resolve(i.GetUniqueLoadID()) == i);
                if (b == null || y == null) continue;
                (seller, buyer, faith, other, sellerShare) = (s, b, d, y, share);
                if (Faiths.Intolerance(d) != 1f) break; // a faith whose intolerance would show
            }
            if (seller == null)
            {
                Log.Message(Tag + "trade (own faith): no seller whose faith a buyer's owner holds, skipped");
                return;
            }
            (List<string> keys, List<float> shares, string majority, float used) = (buyer.faithKeys, buyer.faithShares, buyer.faithMajority, buyer.faithTradeUsed);
            try
            {
                string key = Faiths.KeyOf(faith);
                buyer.faithKeys = new List<string> { key, Faiths.KeyOf(other) };
                buyer.faithShares = new List<float> { 0.5f, 0.5f };
                buyer.faithTradeUsed = 0f;
                Faiths.Notify_Delivery(seller.Settlement, buyer, buyer.population * 0.75f);
                float want = Mathf.Min(Tuning.T.faithTradeCap, Tuning.T.faithTrade * 0.5f * sellerShare * Faiths.Spread(faith));
                float got = TownMix.Get(buyer.faithKeys, buyer.faithShares, key) - 0.5f;
                Expect(bad, g, Near(got, want, Mathf.Max(Eps / 10f, 0.1f * want)), $"a delivery of {faith.name} to a town whose owner holds it gave {got:F5}, expected {want:F5} (intolerance {Faiths.Intolerance(faith):F1} must not apply)");
                Log.Message(Tag + $"trade (own faith): {faith.name} (intolerance {Faiths.Intolerance(faith):F1}) into {buyer.Settlement.LabelCap}: {got:F5}, expected {want:F5}");
            }
            finally
            {
                (buyer.faithKeys, buyer.faithShares, buyer.faithMajority, buyer.faithTradeUsed) = (keys, shares, majority, used);
            }
        }

        private static void Trade_Deliver(LivingWorldComponent c, CompSettlementLife seller, CompSettlementLife buyer, float amount) =>
            LivingWorld.Trade.Deliver(c, seller.Settlement, buyer, 0, amount, out _);

        // ---- Diffusion ----

        /// <summary>
        /// One town step with one neighbour of another faith (every other neighbour made to share the town's own majority, so only it counts):
        /// the foreign share gains as the formula says, doubled at pace 2, held to the cap when the cap is low. The town's mix and its neighbours are put back.
        /// </summary>
        private static void Diffusion(List<string> bad, LivingWorldComponent c)
        {
            const string g = "diffusion";
            LivingWorldTuningDef t = Tuning.T;
            CompSettlementLife town = null, other = null;
            Ideo p = null;
            foreach (CompSettlementLife s in c.activeSettlements)
            {
                p = Faiths.OwnerFaith(s);
                if (p == null || s.faithKeys == null) continue;
                foreach (CompSettlementLife n in c.activeSettlements)
                    if (n != s && Find.WorldGrid.ApproxDistanceInTiles(s.Settlement.Tile, n.Settlement.Tile) <= t.faithDiffuseRange)
                    {
                        town = s;
                        other = n;
                        break;
                    }
                if (town != null) break;
            }
            if (town == null)
            {
                Log.Message(Tag + "diffusion: no two towns within range, skipped");
                return;
            }
            Ideo x = Find.IdeoManager.IdeosListForReading.FirstOrDefault(i => i != p && !i.hidden && Faiths.Resolve(i.GetUniqueLoadID()) == i);
            if (x == null)
            {
                Log.Message(Tag + "diffusion: only one faith in the world, skipped");
                return;
            }
            string pKey = Faiths.KeyOf(p), xKey = Faiths.KeyOf(x);
            var neighbours = new List<CompSettlementLife>();
            c.spatial.Near(town.Settlement.Tile, t.faithDiffuseRange, neighbours);
            var saved = new List<(CompSettlementLife s, List<string> keys, List<float> shares, string majority)>();
            foreach (CompSettlementLife s in neighbours.Concat(new[] { town, other }).Distinct())
                saved.Add((s, s.faithKeys, s.faithShares, s.faithMajority));
            float capBefore = t.faithDiffuseCap, usedBefore = town.faithTradeUsed;
            int rooted = Faiths.StatTookRoot;
            try
            {
                foreach (CompSettlementLife s in neighbours)
                {
                    if (s == town || s == other) continue;
                    s.faithKeys = new List<string> { pKey };
                    s.faithShares = new List<float> { 1f };
                }
                other.faithKeys = new List<string> { xKey };
                other.faithShares = new List<float> { 1f };
                float pull(float pc) => t.faithOwnerPull * Faiths.Zeal(town.Settlement.Faction) * 0.1f * pc;
                float gain(float pc) => t.faithDiffuse * Faiths.Spread(x) * other.population / Mathf.Max(1f, other.population + town.population) * pc / Faiths.Intolerance(p);
                float StepShare(float pc)
                {
                    town.faithKeys = new List<string> { pKey, xKey };
                    town.faithShares = new List<float> { 0.9f, 0.1f };
                    Faiths.TestTownStep(c, town, pc);
                    return TownMix.Get(town.faithKeys, town.faithShares, xKey);
                }
                foreach (float speed in new[] { 1f, 2f })
                {
                    float g1 = Mathf.Min(gain(speed), t.faithDiffuseCap * speed);
                    float want = 0.1f - pull(speed) + g1, got = StepShare(speed);
                    Expect(bad, g, Near(got, want, Mathf.Max(Eps, 0.1f * g1)), $"at pace {speed} the neighbour's faith went 0.1 → {got:F5}, expected {want:F5} (gain {g1:F5})");
                    Expect(bad, g, Near(town.faithShares.Sum(), 1f, Eps) && town.faithKeys.Count <= t.faithMaxPerTown, $"at pace {speed} the mix is not a mix after the step");
                }
                // At pace 2 the gain is twice that at pace 1 (the formula is linear in the pace while the cap does not bind).
                if (gain(1f) * 2f < t.faithDiffuseCap)
                {
                    float d1 = StepShare(1f) - (0.1f - pull(1f)), d2 = StepShare(2f) - (0.1f - pull(2f));
                    Expect(bad, g, Near(d2, 2f * d1, Mathf.Max(Eps, 0.1f * d1)), $"the gain at pace 2 ({d2:F5}) is not twice that at pace 1 ({d1:F5})");
                }
                // A low cap holds the gain of every neighbour together to it.
                float low = Mathf.Max(1e-5f, gain(1f) / 2f);
                t.faithDiffuseCap = low;
                float capped = StepShare(1f);
                Expect(bad, g, Near(capped, 0.1f - pull(1f) + low, Mathf.Max(Eps / 10f, 0.1f * low)), $"with the cap at {low:F5} the gain was {capped - (0.1f - pull(1f)):F5}");
                t.faithDiffuseCap = capBefore;
                Expect(bad, g, Faiths.StatTookRoot == rooted, "a step that raised a faith from 0.1 chronicled a majority");
                Log.Message(Tag + $"diffusion: {other.Settlement.LabelCap} ({x.name}) into {town.Settlement.LabelCap} ({p.name}): gain {gain(1f):F5} per step at pace 1, cap {capBefore}");
            }
            finally
            {
                t.faithDiffuseCap = capBefore;
                foreach ((CompSettlementLife s, List<string> keys, List<float> shares, string majority) in saved)
                    (s.faithKeys, s.faithShares, s.faithMajority) = (keys, shares, majority);
                town.faithTradeUsed = usedBefore;
            }
        }

        // ---- Conquest and settlers (disposable towns) ----

        /// <summary>A found-for-the-test town of the faction at the site nearest to a tile, null when there is no room. Registered like any other: the caller removes it.</summary>
        private static Settlement Disposable(Faction f, PlanetTile near)
        {
            if (!Expansion.TryFindSite(f, near, out PlanetTile site)) return null;
            return SettlementOps.Found(f, site, 70f);
        }

        private static void RemoveChronicleAfter(LivingWorldComponent c, int lastId) => c.chronicle.entries.RemoveAll(e => e.id > lastId);

        private static int LastEntryId(LivingWorldComponent c) => c.chronicle.entries.Count == 0 ? 0 : c.chronicle.entries[c.chronicle.entries.Count - 1].id;

        /// <summary>A conqueror with a visible faith and a defender of another faith that holds at least three towns; false when the world has none.</summary>
        private static bool FindPair(LivingWorldComponent c, out FactionState attackerState, out FactionState defenderState)
        {
            foreach (FactionState a in c.factionStates)
            {
                if (a.faction == null || a.faction.defeated || !Diplomacy.Diplomatic(a.faction) || a.settlements.Count == 0 || a.faction.ideos?.PrimaryIdeo == null || a.faction.ideos.PrimaryIdeo.hidden) continue;
                foreach (FactionState d in c.factionStates)
                {
                    if (d == a || d.faction == null || d.faction.defeated || !Diplomacy.Diplomatic(d.faction) || d.settlements.Count < 3 || d.faction.ideos?.PrimaryIdeo == null) continue;
                    if (d.faction.ideos.PrimaryIdeo == a.faction.ideos.PrimaryIdeo || d.faction.ideos.PrimaryIdeo.hidden) continue;
                    (attackerState, defenderState) = (a, d);
                    return true;
                }
            }
            (attackerState, defenderState) = (null, null);
            return false;
        }

        /// <summary>
        /// A forced Battle.Resolve capture of a disposable town gives the conqueror's faith faithConquest × zeal of it; a direct SettlementOps.Capture
        /// (what a liberation or a rising does) leaves the mix as it was.
        /// </summary>
        private static void Conquest(List<string> bad, LivingWorldComponent c)
        {
            const string g = "conquest";
            if (!FindPair(c, out FactionState attackerState, out FactionState defenderState))
            {
                Log.Message(Tag + "conquest: no two factions of different faiths, skipped");
                return;
            }
            Faction attacker = attackerState.faction, defender = defenderState.faction;
            PlanetTile near = defenderState.settlements[0].Settlement.Tile;
            Settlement forced = Disposable(defender, near), direct = null;
            if (forced == null)
            {
                Log.Message(Tag + "conquest: no room for a disposable town, skipped");
                return;
            }
            int lastId = LastEntryId(c);
            (float treasuryA, float weariA) = (attackerState.treasury, attackerState.warWeariness);
            (float treasuryD, float weariD) = (defenderState.treasury, defenderState.warWeariness);
            // What a capture changes in the conqueror: Rulers (goal progress) and KnowHow (tech progress; a full bar would advance the age, queue a split and
            // change every town's profile, which the test cannot take back). The bar starts empty, so the two captures here (at most 0.4) cannot fill it.
            (float techA, int techBonusA, int goalA) = (attackerState.techProgress, attackerState.techBonus, attackerState.goalProgress);
            attackerState.techProgress = 0f;
            var grievancesA = attackerState.grievances.Select(x => new Grievance { otherFactionId = x.otherFactionId, amount = x.amount, reason = x.reason, sinceTicks = x.sinceTicks }).ToList();
            var grievancesD = defenderState.grievances.Select(x => new Grievance { otherFactionId = x.otherFactionId, amount = x.amount, reason = x.reason, sinceTicks = x.sinceTicks }).ToList();
            int rootedBefore = Faiths.StatTookRoot;
            Battle.TestForceCapture = true;
            Rand.PushState(4242);
            try
            {
                CompSettlementLife town = forced.GetComponent<CompSettlementLife>();
                Expect(bad, g, Faiths.EnsureMix(town) && town.faithKeys.Count == 1, "the disposable town has no single-faith mix to start from");
                string defenderKey = Faiths.KeyOf(defender.ideos.PrimaryIdeo), conquerorKey = Faiths.KeyOf(attacker.ideos.PrimaryIdeo);
                // A town that has no mix when it is taken keeps its old owner's faith (the mix is made before the capture, not after it).
                town.faithKeys = null;
                town.faithShares = null;
                town.garrison = 0f;
                BattleResult r = AuditFChecks.HostileBattle(attacker, null, town, 1e6f);
                Expect(bad, g, r.captured && forced.Faction == attacker, $"the forced battle did not capture the town (won {r.attackerWon}, captured {r.captured}, owner {forced.Faction?.Name})");
                float want = Mathf.Min(1f, Tuning.T.faithConquest * Faiths.Zeal(attacker));
                float got = TownMix.Get(town.faithKeys, town.faithShares, conquerorKey);
                Expect(bad, g, Near(got, want, Eps), $"after the conquest {attacker.ideos.PrimaryIdeo.name} holds {got:F4} of the town, expected {want:F4} (faithConquest × zeal)");
                Expect(bad, g, Near(TownMix.Get(town.faithKeys, town.faithShares, defenderKey), 1f - want, Eps) && Near(town.faithShares.Sum(), 1f, Eps), "the old faith did not keep the rest");
                // The old faith is still the town's majority: that is not a faith taking root.
                Expect(bad, g, 1f - want < 0.5f || town.faithMajority == defenderKey, "the old faith of a conquered town was not acknowledged as its majority");
                Faiths.TestTownStep(c, town, 1f);
                Expect(bad, g, Faiths.StatTookRoot == rootedBefore && !c.chronicle.entries.Any(e => e.id > lastId && e.def == LWChronicleDefOf.LW_FaithTookRoot), "the step after a conquest announced the old faith as having taken root");
                // A direct capture leaves the mix alone.
                direct = Disposable(defender, near);
                if (direct != null)
                {
                    CompSettlementLife second = direct.GetComponent<CompSettlementLife>();
                    Faiths.EnsureMix(second);
                    List<string> keysBefore = new List<string>(second.faithKeys);
                    List<float> sharesBefore = new List<float>(second.faithShares);
                    SettlementOps.Capture(direct, attacker);
                    Faiths.Notify_Rebelled(second);
                    Expect(bad, g, second.faithKeys.SequenceEqual(keysBefore) && second.faithShares.SequenceEqual(sharesBefore), "a capture outside a battle changed the town's faiths");
                    // The people of a risen or liberated town keep their faith and are not news.
                    Expect(bad, g, second.faithMajority == Faiths.KeyOf(defender.ideos.PrimaryIdeo), "the faith of a town that changed hands without a battle was not acknowledged as its majority");
                    Faiths.TestTownStep(c, second, 1f);
                    Expect(bad, g, Faiths.StatTookRoot == rootedBefore, "the step after a rising announced the people's own faith as having taken root");
                }
                else Log.Message(Tag + "conquest: no room for a second disposable town, the direct capture case is skipped");
                Expect(bad, g, attackerState.techBonus == techBonusA, $"the captures advanced the attacker's age (bonus {techBonusA} → {attackerState.techBonus}), which the test cannot undo");
                Log.Message(Tag + $"conquest: {attacker.Name} ({attacker.ideos.PrimaryIdeo.name}) took a disposable town of {defender.Name}: {got:P1} (zeal {Faiths.Zeal(attacker):F2})");
            }
            finally
            {
                Battle.TestForceCapture = false;
                Rand.PopState();
                Faiths.StatTookRoot = rootedBefore;
                if (forced != null && !forced.Destroyed) forced.Destroy();
                if (direct != null && !direct.Destroyed) direct.Destroy();
                (attackerState.treasury, attackerState.warWeariness, attackerState.techProgress, attackerState.techBonus, attackerState.goalProgress) = (treasuryA, weariA, techA, techBonusA, goalA);
                (defenderState.treasury, defenderState.warWeariness) = (treasuryD, weariD);
                attackerState.grievances.Clear();
                attackerState.grievances.AddRange(grievancesA);
                defenderState.grievances.Clear();
                defenderState.grievances.AddRange(grievancesD);
                RemoveChronicleAfter(c, lastId);
                c.RebuildIndexes(seedMissing: false);
            }
        }

        /// <summary>
        /// A town the colony takes and holds (Tributaries.StageCapture, the capture of a transfer) keeps its people's faith, as after a rising: the old faith is
        /// acknowledged as the town's majority and the next step does not announce it as having taken root.
        /// </summary>
        private static void TributaryCapture(List<string> bad, LivingWorldComponent c)
        {
            const string g = "tributary capture";
            if (!FindPair(c, out FactionState clientState, out FactionState oldState))
            {
                Log.Message(Tag + "tributary capture: no two factions of different faiths, skipped");
                return;
            }
            Faction client = clientState.faction, old = oldState.faction;
            Settlement held = Disposable(old, oldState.settlements[0].Settlement.Tile);
            if (held == null)
            {
                Log.Message(Tag + "tributary capture: no room for a disposable town, skipped");
                return;
            }
            int lastId = LastEntryId(c), rootedBefore = Faiths.StatTookRoot;
            (float treasury, float weariness) = (clientState.treasury, clientState.warWeariness);
            (float treasuryOld, float weariOld) = (oldState.treasury, oldState.warWeariness);
            // What a capture changes in the conqueror: Rulers (goal progress) and KnowHow (tech progress; a full bar would advance the age, queue a split and
            // change every town's profile, which the test cannot take back). The bar starts empty, so one capture cannot fill it.
            (float techProgress, int techBonus, int goalProgress) = (clientState.techProgress, clientState.techBonus, clientState.goalProgress);
            clientState.techProgress = 0f;
            try
            {
                CompSettlementLife town = held.GetComponent<CompSettlementLife>();
                // No mix yet: the capture must make it while the old owner still is the owner (else the client's faith alone would seed it).
                town.faithKeys = null;
                town.faithShares = null;
                town.faithMajority = null;
                var record = new TributaryRecord { townName = held.Label, settlementId = held.ID, oldFactionId = old.loadID, clientFactionId = client.loadID };
                Tributaries.StageCapture(c, record, held, client);
                string oldKey = Faiths.KeyOf(old.ideos.PrimaryIdeo);
                Expect(bad, g, held.Faction == client, $"the town did not change hands (owner {held.Faction?.Name})");
                Expect(bad, g, clientState.techBonus == techBonus && clientState.techProgress <= 0.2f + 1e-4f, $"the capture advanced the client's age (bonus {techBonus} → {clientState.techBonus}, progress {clientState.techProgress:F2}), which the test cannot undo");
                Expect(bad, g, town.faithKeys != null && Near(TownMix.Get(town.faithKeys, town.faithShares, oldKey), 1f, Eps), "the town did not keep its old owner's faith whole");
                Expect(bad, g, town.faithMajority == oldKey, "the old faith of a held town was not acknowledged as its majority");
                Faiths.TestTownStep(c, town, 1f);
                Expect(bad, g, Faiths.StatTookRoot == rootedBefore && !c.chronicle.entries.Any(e => e.id > lastId && e.def == LWChronicleDefOf.LW_FaithTookRoot), "the step after a tributary capture announced the old faith as having taken root");
                Log.Message(Tag + $"tributary capture: {client.Name} holds a disposable town of {old.Name}, majority {town.faithMajority}");
            }
            finally
            {
                Faiths.StatTookRoot = rootedBefore;
                if (!held.Destroyed) held.Destroy();
                (clientState.treasury, clientState.warWeariness) = (treasury, weariness);
                (clientState.techProgress, clientState.techBonus, clientState.goalProgress) = (techProgress, techBonus, goalProgress);
                (oldState.treasury, oldState.warWeariness) = (treasuryOld, weariOld);
                RemoveChronicleAfter(c, lastId);
                c.RebuildIndexes(seedMissing: false);
            }
        }

        /// <summary>Settlers found a town through Expansion.Settle: it has a copy of the origin's mix (not the same lists).</summary>
        private static void Settlers(List<string> bad, LivingWorldComponent c)
        {
            const string g = "settlers";
            CompSettlementLife origin = null;
            Ideo x = null;
            foreach (CompSettlementLife s in c.activeSettlements)
            {
                Ideo p = Faiths.OwnerFaith(s);
                if (p == null || s.faithKeys == null || SettlementOps.Protected(s.Settlement)) continue;
                x = Find.IdeoManager.IdeosListForReading.FirstOrDefault(i => i != p && !i.hidden && Faiths.Resolve(i.GetUniqueLoadID()) == i);
                if (x == null) break;
                origin = s;
                break;
            }
            if (origin == null)
            {
                Log.Message(Tag + "settlers: no origin town or only one faith in the world, skipped");
                return;
            }
            Faction f = origin.Settlement.Faction;
            if (!Expansion.TryFindSite(f, origin.Settlement.Tile, out PlanetTile site))
            {
                Log.Message(Tag + "settlers: no site for a new town, skipped");
                return;
            }
            (List<string> keys, List<float> shares, string majority) = (origin.faithKeys, origin.faithShares, origin.faithMajority);
            int lastId = LastEntryId(c), goal = c.StateFor(f)?.goalProgress ?? 0;
            Settlement founded = null;
            try
            {
                string pKey = Faiths.KeyOf(Faiths.OwnerFaith(origin)), xKey = Faiths.KeyOf(x);
                origin.faithKeys = new List<string> { pKey, xKey };
                origin.faithShares = new List<float> { 0.7f, 0.3f };
                founded = Expansion.Settle(c, f, origin.Settlement, site, 30f);
                if (founded == null)
                {
                    Log.Message(Tag + "settlers: the site was refused on arrival (borders), skipped");
                    return;
                }
                CompSettlementLife town = founded.GetComponent<CompSettlementLife>();
                Expect(bad, g, town.faithKeys != null && town.faithKeys.SequenceEqual(origin.faithKeys) && town.faithShares.SequenceEqual(origin.faithShares), "the new town does not hold its origin's faiths");
                Expect(bad, g, !ReferenceEquals(town.faithKeys, origin.faithKeys) && !ReferenceEquals(town.faithShares, origin.faithShares), "the new town shares its origin's lists");
            }
            finally
            {
                (origin.faithKeys, origin.faithShares, origin.faithMajority) = (keys, shares, majority);
                if (founded != null && !founded.Destroyed) founded.Destroy();
                if (c.StateFor(f) is FactionState fs) fs.goalProgress = goal;
                RemoveChronicleAfter(c, lastId);
                c.RebuildIndexes(seedMissing: false);
            }
        }

        // ---- The majority announcement ----

        /// <summary>
        /// A foreign faith that holds the town is announced once; one that was acknowledged (the town's own people, as after a conquest or a rising) is
        /// not; once it has fallen well below half it can be announced again. The town and its neighbours are put back, and the chronicle and counter too.
        /// </summary>
        private static void Majority(List<string> bad, LivingWorldComponent c)
        {
            const string g = "majority";
            CompSettlementLife town = null;
            Ideo p = null, x = null;
            foreach (CompSettlementLife s in c.activeSettlements)
            {
                p = Faiths.OwnerFaith(s);
                if (p == null || s.faithKeys == null) continue;
                x = Find.IdeoManager.IdeosListForReading.FirstOrDefault(i => i != p && !i.hidden && Faiths.Resolve(i.GetUniqueLoadID()) == i);
                if (x == null) break;
                town = s;
                break;
            }
            if (town == null)
            {
                Log.Message(Tag + "majority: no town or only one faith in the world, skipped");
                return;
            }
            Ideo y = Find.IdeoManager.IdeosListForReading.FirstOrDefault(i => i != p && i != x && !i.hidden && Faiths.Resolve(i.GetUniqueLoadID()) == i);
            string pKey = Faiths.KeyOf(p), xKey = Faiths.KeyOf(x);
            var neighbours = new List<CompSettlementLife>();
            c.spatial.Near(town.Settlement.Tile, Tuning.T.faithDiffuseRange, neighbours);
            var saved = new List<(CompSettlementLife s, List<string> keys, List<float> shares, string majority)>();
            foreach (CompSettlementLife s in neighbours.Concat(new[] { town }).Distinct())
                saved.Add((s, s.faithKeys, s.faithShares, s.faithMajority));
            float used = town.faithTradeUsed;
            int lastId = LastEntryId(c), rooted = Faiths.StatTookRoot;
            int Announced() => c.chronicle.entries.Count(e => e.id > lastId && e.def == LWChronicleDefOf.LW_FaithTookRoot);
            void Set(float pShare, string majority)
            {
                town.faithKeys = new List<string> { pKey, xKey };
                town.faithShares = new List<float> { pShare, 1f - pShare };
                town.faithMajority = majority;
            }
            try
            {
                // Neighbours of the foreign faith carry nothing in (they share the town's own majority while it is the foreign one).
                foreach (CompSettlementLife s in neighbours)
                {
                    if (s == town) continue;
                    s.faithKeys = new List<string> { xKey };
                    s.faithShares = new List<float> { 1f };
                }
                Set(0.35f, null);
                Faiths.TestTownStep(c, town, 1f);
                Expect(bad, g, Faiths.StatTookRoot == rooted + 1 && Announced() == 1 && town.faithMajority == xKey, $"a foreign faith holding 65 % was announced {Faiths.StatTookRoot - rooted} times (majority {town.faithMajority})");
                Faiths.TestTownStep(c, town, 1f);
                Expect(bad, g, Faiths.StatTookRoot == rooted + 1 && Announced() == 1, "the same majority was announced again at the next step");
                Set(0.35f, xKey);
                Faiths.TestTownStep(c, town, 1f);
                Expect(bad, g, Faiths.StatTookRoot == rooted + 1 && town.faithMajority == xKey, "a majority that was acknowledged was announced");
                // The owner's faith holding half again clears it.
                Set(0.7f, xKey);
                Faiths.TestTownStep(c, town, 1f);
                Expect(bad, g, town.faithMajority == null, "the owner's faith holding most of the town did not clear the announced majority");
                // Well below half (no faith holding the town) it is forgotten too, and holding the town again is news again.
                if (y != null)
                {
                    town.faithKeys = new List<string> { pKey, xKey, Faiths.KeyOf(y) };
                    town.faithShares = new List<float> { 0.45f, 0.3f, 0.25f };
                    town.faithMajority = xKey;
                    Faiths.TestTownStep(c, town, 1f);
                    Expect(bad, g, town.faithMajority == null, "a faith that fell to 30 % of a town no faith holds is still the announced majority");
                }
                else Log.Message(Tag + "majority: only two faiths in the world, the forgetting case is skipped");
                Set(0.35f, null);
                Faiths.TestTownStep(c, town, 1f);
                Expect(bad, g, Faiths.StatTookRoot == rooted + 2 && Announced() == 2, "a faith that came back to the majority was not announced again");
            }
            finally
            {
                foreach ((CompSettlementLife s, List<string> keys, List<float> shares, string majority) in saved)
                    (s.faithKeys, s.faithShares, s.faithMajority) = (keys, shares, majority);
                town.faithTradeUsed = used;
                Faiths.StatTookRoot = rooted;
                RemoveChronicleAfter(c, lastId);
            }
        }

        // ---- Faiths queued for removal ----

        /// <summary>
        /// An ideo in the manager's removal queue does not resolve, and a mix that holds it loses it at the next step. The queue is put back. Also: the
        /// derived caches have a clear day after the first use (a game without history once never cleared them).
        /// </summary>
        private static void RemovalQueue(List<string> bad, LivingWorldComponent c)
        {
            const string g = "removal queue";
            Faiths.TestInvalidate();
            Faiths.Resolve("Ideo_0");
            Expect(bad, g, Faiths.TestCacheClearDay != int.MinValue, "the faith caches were never given a clear day");
            List<Ideo> queue = Faiths.TestRemovalQueue();
            if (queue == null)
            {
                Log.Message(Tag + "removal queue: the ideo manager's queue was not found, skipped");
                return;
            }
            CompSettlementLife town = c.activeSettlements.FirstOrDefault(s => Faiths.OwnerFaith(s) != null && s.faithKeys != null);
            Ideo p = town == null ? null : Faiths.OwnerFaith(town);
            Ideo x = p == null ? null : Find.IdeoManager.IdeosListForReading.FirstOrDefault(i => i != p && !i.hidden && Faiths.Resolve(i.GetUniqueLoadID()) == i);
            if (x == null)
            {
                Log.Message(Tag + "removal queue: no town or only one faith in the world, skipped");
                return;
            }
            string pKey = Faiths.KeyOf(p), xKey = Faiths.KeyOf(x);
            (List<string> keys, List<float> shares, string majority, float used) = (town.faithKeys, town.faithShares, town.faithMajority, town.faithTradeUsed);
            int lastId = LastEntryId(c), rooted = Faiths.StatTookRoot;
            try
            {
                queue.Add(x);
                Faiths.TestInvalidate();
                Expect(bad, g, Faiths.Resolve(xKey) == null && Faiths.ResolveId(x.id) == null, $"{x.name} resolves while it is queued for removal");
                town.faithKeys = new List<string> { pKey, xKey };
                town.faithShares = new List<float> { 0.7f, 0.3f };
                town.faithMajority = null;
                Faiths.TestTownStep(c, town, 1f);
                Expect(bad, g, !town.faithKeys.Contains(xKey) && Near(town.faithShares.Sum(), 1f, Eps), $"{x.name} stayed in a mix while queued for removal ({string.Join(",", town.faithKeys)})");
            }
            finally
            {
                queue.Remove(x);
                Faiths.TestInvalidate();
                (town.faithKeys, town.faithShares, town.faithMajority, town.faithTradeUsed) = (keys, shares, majority, used);
                Faiths.StatTookRoot = rooted;
                RemoveChronicleAfter(c, lastId);
            }
            Expect(bad, g, Faiths.Resolve(xKey) == x && !queue.Contains(x), $"{x.name} does not resolve again after the queue is put back");
        }

        // ---- Diplomacy ----

        private static readonly string[] DiversityNames =
        {
            "IdeoDiversity_Abhorrent", "IdeoDiversity_Horrible", "IdeoDiversity_Disapproved", "IdeoDiversity_Standard", "IdeoDiversity_Approved", "IdeoDiversity_Respected", "IdeoDiversity_Exalted",
        };
        private static readonly float[] DiversityIntolerance = { 2f, 1.5f, 1.2f, 1f, 0.9f, 0.8f, 0.7f };

        /// <summary>The test's own reading of a faith's diversity precept (the same table by another route: precepts looked up by name here).</summary>
        private static int Level(Ideo ideo)
        {
            for (int i = 0; i < DiversityNames.Length; i++)
                if (DefDatabase<PreceptDef>.GetNamedSilentFail(DiversityNames[i]) is PreceptDef def && ideo.HasPrecept(def)) return i;
            return 3;
        }

        /// <summary>The meme compatibility the world's situations give two faiths, worked out here from the defs themselves: each def once if it applies in either direction.</summary>
        private static int HandOffset(Ideo a, Ideo b, string leaveOut = null)
        {
            int sum = 0;
            foreach (GoodwillSituationDef d in DefDatabase<GoodwillSituationDef>.AllDefsListForReading)
            {
                if (!(d.Worker is GoodwillSituationWorker_MemeCompatibility) || d.defName == leaveOut || d.meme == null) continue;
                bool Applies(Ideo x, Ideo y) => x.memes.Contains(d.meme) && (d.versusAll || (d.otherMeme != null && y.memes.Contains(d.otherMeme)));
                if (Applies(a, b) || Applies(b, a)) sum += d.naturalGoodwillOffset;
            }
            return sum;
        }

        /// <summary>The factions whose pairs drift and that have a primary faith (as <see cref="Faiths"/> collects them), in the component's order.</summary>
        private static List<FactionState> DriftStates(LivingWorldComponent c) =>
            c.factionStates.Where(fs => fs.faction != null && FactionState.IsSimulated(fs.faction) && Diplomacy.Diplomatic(fs.faction) && fs.settlements.Count > 0 && fs.faction.ideos?.PrimaryIdeo != null).ToList();

        /// <summary>The drift term before the re-centring, worked out here by hand: −0.1 times the greater intolerance plus the meme compatibility.</summary>
        private static float HandRaw(Ideo pa, Ideo pb) =>
            -0.1f * Mathf.Max(DiversityIntolerance[Level(pa)], DiversityIntolerance[Level(pb)]) + Tuning.T.faithMemeScale * HandOffset(pa, pb);

        private static void PairDrift(List<string> bad, LivingWorldComponent c)
        {
            const string g = "pair drift";
            List<FactionState> states = DriftStates(c);
            GoodwillSituationDef sameIdeo = DefDatabase<GoodwillSituationDef>.GetNamedSilentFail("SameIdeo");
            Expect(bad, g, sameIdeo == null || !(sameIdeo.Worker is GoodwillSituationWorker_MemeCompatibility), "the same-ideo situation uses the meme compatibility worker, so it would be counted as a meme pair");
            // The mean of the raw term over the different-faith pairs: the formula re-centres on it.
            double rawSum = 0;
            int pairCount = 0;
            for (int i = 0; i < states.Count; i++)
                for (int j = i + 1; j < states.Count; j++)
                {
                    Ideo pa = states[i].faction.ideos.PrimaryIdeo, pb = states[j].faction.ideos.PrimaryIdeo;
                    if (pa == pb) continue;
                    rawSum += HandRaw(pa, pb);
                    pairCount++;
                }
            float meanRaw = pairCount == 0 ? 0f : (float)(rawSum / pairCount);
            int checkedPairs = 0, coreligionists = 0;
            foreach (FactionState x in states)
                foreach (FactionState y in states)
                {
                    if (x.factionId >= y.factionId || x.faction.ideos.PrimaryIdeo == y.faction.ideos.PrimaryIdeo) continue;
                    Ideo pa = x.faction.ideos.PrimaryIdeo, pb = y.faction.ideos.PrimaryIdeo;
                    Faiths.EnsureAggregate(x);
                    Faiths.EnsureAggregate(y);
                    float drift = -0.1f + (HandRaw(pa, pb) - meanRaw);
                    if (TownMix.Get(y.faithKeys, y.faithShares, pa.GetUniqueLoadID()) >= 0.2f || TownMix.Get(x.faithKeys, x.faithShares, pb.GetUniqueLoadID()) >= 0.2f)
                    {
                        drift += 0.1f;
                        coreligionists++;
                    }
                    float want = Mathf.Clamp(drift, -0.45f, 0.2f), got = Faiths.PairDrift(x, y);
                    Expect(bad, g, Near(got, want, 1e-5f) && Near(Faiths.PairDrift(y, x), want, 1e-5f), $"{x.Name} ({pa.name}) and {y.Name} ({pb.name}): drift {got:F4}, expected {want:F4}");
                    checkedPairs++;
                }
            Log.Message(Tag + $"pair drift: {checkedPairs} pairs of different faiths match the hand count ({coreligionists} with co-religionists), mean raw term {meanRaw:F4}");
            // Same faith: +0.2, however many memes.
            if (states.Count > 0) Expect(bad, g, Near(Faiths.PairDrift(states[0], states[0]), 0.2f, 1e-6f), "two factions of one faith do not drift +0.2");
            // Memes: two sides that both hold a meme that applies to everyone count it once.
            MemeDef sm = DefDatabase<MemeDef>.GetNamedSilentFail("Supremacist");
            Ideo supremacist = sm == null ? null : Find.IdeoManager.IdeosListForReading.FirstOrDefault(i => i.memes.Contains(sm));
            Ideo second = supremacist == null ? null : Find.IdeoManager.IdeosListForReading.FirstOrDefault(i => i != supremacist && i.memes.Contains(sm));
            GoodwillSituationDef all = DefDatabase<GoodwillSituationDef>.GetNamedSilentFail("Supremacist_All");
            if (supremacist != null && second != null && all != null)
            {
                int with = Faiths.MemeOffset(supremacist, second), without = HandOffset(supremacist, second, "Supremacist_All");
                Expect(bad, g, with - without == all.naturalGoodwillOffset, $"two Supremacist faiths count Supremacist_All {with - without} times its {all.naturalGoodwillOffset}, expected once");
                Log.Message(Tag + $"pair drift: {supremacist.name} and {second.name} are both Supremacist: offset {with} (without that situation {without})");
            }
            else Log.Message(Tag + "pair drift: no two Supremacist faiths in this world, the once-per-pair case is skipped");
            // The pure meme count: an ideo with itself, and the symmetry.
            Ideo any = Find.IdeoManager.IdeosListForReading.FirstOrDefault(i => !i.hidden);
            Ideo another = Find.IdeoManager.IdeosListForReading.FirstOrDefault(i => i != any && !i.hidden);
            if (any != null && another != null)
                Expect(bad, g, Faiths.MemeOffset(any, another) == Faiths.MemeOffset(another, any) && Faiths.MemeOffset(any, any) == HandOffset(any, any), "the meme offset is not symmetric, or an ideo with itself counts the same-ideo situation");
        }

        /// <summary>
        /// The different-faith drift is re-centred: with the co-religionist bonus out of the way (every faction's mix is its own faith alone) the mean of the final
        /// drift over the world's different-faith pairs is the old fixed −0.1, the pairs keep the order of their raw term (and its differences, unless the clamp
        /// holds one), and the history line's means are the same numbers.
        /// </summary>
        private static void PairDriftCentred(List<string> bad, LivingWorldComponent c)
        {
            const string g = "pair drift (re-centred)";
            List<FactionState> states = DriftStates(c);
            var pairs = new List<(FactionState x, FactionState y, float raw)>();
            for (int i = 0; i < states.Count; i++)
                for (int j = i + 1; j < states.Count; j++)
                {
                    Ideo pa = states[i].faction.ideos.PrimaryIdeo, pb = states[j].faction.ideos.PrimaryIdeo;
                    if (pa != pb) pairs.Add((states[i], states[j], HandRaw(pa, pb)));
                }
            if (pairs.Count < 2)
            {
                Log.Message(Tag + $"pair drift (re-centred): {pairs.Count} pair(s) of different faiths, at least two are needed, skipped");
                return;
            }
            var saved = states.Select(fs => (fs.faithKeys, fs.faithShares)).ToList();
            try
            {
                foreach (FactionState fs in states)
                {
                    fs.faithKeys = new List<string> { fs.faction.ideos.PrimaryIdeo.GetUniqueLoadID() };
                    fs.faithShares = new List<float> { 1f };
                }
                Faiths.TestInvalidate();
                float meanRaw = pairs.Average(p => p.raw), spread = pairs.Max(p => p.raw) - pairs.Min(p => p.raw);
                var got = new List<float>();
                bool clamped = false;
                double sum = 0;
                foreach ((FactionState x, FactionState y, float raw) in pairs)
                {
                    float unclamped = -0.1f + (raw - meanRaw), drift = Faiths.PairDrift(x, y);
                    if (unclamped < -0.45f || unclamped > 0.2f) clamped = true;
                    Expect(bad, g, Near(drift, Mathf.Clamp(unclamped, -0.45f, 0.2f), 1e-4f), $"{x.Name} and {y.Name}: drift {drift:F4}, expected {Mathf.Clamp(unclamped, -0.45f, 0.2f):F4} (raw {raw:F4}, mean raw {meanRaw:F4})");
                    got.Add(drift);
                    sum += drift;
                }
                float mean = (float)(sum / pairs.Count);
                if (!clamped) Expect(bad, g, Near(mean, -0.1f, 1e-4f), $"the mean drift over {pairs.Count} pairs of different faiths is {mean:F4}, not −0.1");
                for (int i = 0; i < pairs.Count; i++)
                    for (int j = 0; j < pairs.Count; j++)
                    {
                        if (pairs[i].raw >= pairs[j].raw - 1e-6f) continue;
                        Expect(bad, g, got[i] <= got[j] + 1e-5f, $"pair {i} has a lower raw term than pair {j} ({pairs[i].raw:F4} < {pairs[j].raw:F4}) but drifts higher ({got[i]:F4} > {got[j]:F4})");
                        if (!clamped) Expect(bad, g, Near(got[j] - got[i], pairs[j].raw - pairs[i].raw, 1e-4f), $"pairs {i} and {j} differ by {got[j] - got[i]:F4} in drift, by {pairs[j].raw - pairs[i].raw:F4} in the raw term");
                    }
                // Stable (once a day): the same numbers on the next call, and the other way round.
                for (int i = 0; i < pairs.Count; i++)
                    Expect(bad, g, Faiths.PairDrift(pairs[i].x, pairs[i].y) == got[i] && Faiths.PairDrift(pairs[i].y, pairs[i].x) == got[i], $"pair {i} does not drift the same on a second call or the other way round");
                // The history line's numbers.
                Faiths.DriftStats(c, out int statPairs, out float statRaw, out float statFinal);
                Expect(bad, g, statPairs == pairs.Count && Near(statRaw, meanRaw, 1e-4f) && Near(statFinal, mean, 1e-4f),
                       $"the history line has {statPairs} pairs, mean raw {statRaw:F4}, mean drift {statFinal:F4}; expected {pairs.Count}, {meanRaw:F4}, {mean:F4}");
                Log.Message(Tag + $"pair drift (re-centred): {pairs.Count} pairs, raw {pairs.Min(p => p.raw):F4}..{pairs.Max(p => p.raw):F4} (mean {meanRaw:F4}) → drift {got.Min():F4}..{got.Max():F4}, mean {mean:F4}{(clamped ? " (the clamp holds a pair, mean not checked)" : "")}{(spread < 1e-6f ? "; every pair has the same raw term, the order is not tested" : "")}");
            }
            finally
            {
                for (int i = 0; i < states.Count; i++) (states[i].faithKeys, states[i].faithShares) = saved[i];
                Faiths.TestInvalidate();
            }
        }

        // ---- Unrest ----

        private static void Unrest(List<string> bad, LivingWorldComponent c)
        {
            const string g = "unrest";
            LivingWorldTuningDef t = Tuning.T;
            // One town per diversity level found among the owners' faiths (the tolerant ones included).
            var byLevel = new Dictionary<int, CompSettlementLife>();
            foreach (CompSettlementLife s in c.activeSettlements)
                if (Faiths.OwnerFaith(s) is Ideo p && s.faithKeys != null && !byLevel.ContainsKey(Level(p))) byLevel[Level(p)] = s;
            Ideo foreign = Find.IdeoManager.IdeosListForReading.FirstOrDefault(i => !i.hidden);
            var tested = new List<string>();
            foreach (KeyValuePair<int, CompSettlementLife> kv in byLevel)
            {
                CompSettlementLife s = kv.Value;
                Ideo p = Faiths.OwnerFaith(s);
                Ideo other = Find.IdeoManager.IdeosListForReading.FirstOrDefault(i => i != p && Faiths.Resolve(i.GetUniqueLoadID()) == i) ?? foreign;
                Ideo ruler = s.Settlement.Faction.leader?.Ideo;
                (List<string> keys, List<float> shares) = (s.faithKeys, s.faithShares);
                try
                {
                    foreach (float own in new[] { 1f, 0.5f, 0.3f, 0f })
                    {
                        s.faithKeys = new List<string> { p.GetUniqueLoadID(), other.GetUniqueLoadID() };
                        s.faithShares = new List<float> { own, 1f - own };
                        float rulers = own;
                        if (ruler != null && ruler != p)
                            rulers += TownMix.Get(s.faithKeys, s.faithShares, Faiths.KeyOf(ruler));
                        float want = Mathf.Min(t.faithUnrest * Mathf.Clamp01((0.5f - rulers) / 0.5f) * DiversityIntolerance[kv.Key], t.faithUnrestMax);
                        float got = Faiths.UnrestTerm(s);
                        Expect(bad, g, Near(got, want, 1e-6f), $"owner share {own:F1}, rulers {rulers:F1} under diversity level {kv.Key} ({p.name}): unrest term {got:F4}, expected {want:F4}");
                        if (own >= 0.5f) Expect(bad, g, got == 0f, $"a town that is half its owner's faith has unrest term {got:F4}");
                    }
                    tested.Add(DiversityNames[kv.Key].Replace("IdeoDiversity_", ""));
                }
                finally
                {
                    (s.faithKeys, s.faithShares) = (keys, shares);
                }
            }
            Log.Message(Tag + $"unrest: the term checked under diversity precepts {string.Join(", ", tested)}");
            // Occupation and faith do not add: the stronger counts.
            float baseline = SettlementEconomy.UnrestTarget(0f, false, 0.5f, 0f, 0f);
            Expect(bad, g, Near(SettlementEconomy.UnrestTarget(0f, false, 0.5f, 0.45f, 0.3f) - baseline, 0.45f, 1e-6f), "an occupied town with a faith term of 0.3 does not take max(0.45, 0.3) over the baseline");
            Expect(bad, g, Near(SettlementEconomy.UnrestTarget(0f, false, 0.5f, 0f, 0.3f) - baseline, 0.3f, 1e-6f), "an unoccupied town does not take its faith term alone");
            Expect(bad, g, Near(SettlementEconomy.UnrestTarget(0f, false, 0.5f, 0.45f, 0f) - baseline, 0.45f, 1e-6f), "the occupation term alone (faith inert) changed");
            Expect(bad, g, SettlementEconomy.UnrestTarget(1f, true, 0f, 0.45f, 0.3f) <= 1f, "the unrest target left 0..1");
        }

        // ---- What a faith fits ----

        private static void Fits(List<string> bad)
        {
            const string g = "fits";
            var defs = DefDatabase<FactionDef>.AllDefsListForReading.Where(d => d.humanlikeFaction && !d.isPlayer && !d.hidden).ToList();
            var ideos = Find.IdeoManager.IdeosListForReading.ToList();
            int ritualRefused = 0, apparelRefused = 0, cultureOnly = 0, accepted = 0;
            bool ritualChecked = false, apparelChecked = false, cultureChecked = false;
            foreach (FactionDef def in defs)
                foreach (Ideo ideo in ideos)
                {
                    bool fits = Faiths.FaithFits(def, ideo);
                    if (fits) accepted++;
                    if (!ritualChecked && ideo.PreceptsListForReading.OfType<Precept_Ritual>().Any(r => !RitualPatternDef.CanUseWithTechLevel(def.techLevel, r.minTechLevel, r.maxTechLevel)))
                    {
                        ritualRefused++;
                        Expect(bad, g, !fits, $"{ideo.name} has a ritual {def.techLevel} people cannot use, and still fits {def.defName}");
                        ritualChecked = true;
                    }
                    if (!apparelChecked && ideo.PreceptsListForReading.OfType<Precept_Role>().Any(r => !r.apparelRequirements.NullOrEmpty() && r.apparelRequirements.Any(q => !q.Compatible(ideo, def))))
                    {
                        apparelRefused++;
                        Expect(bad, g, !fits, $"{ideo.name} has a role whose apparel {def.defName} cannot meet, and still fits it");
                        apparelChecked = true;
                    }
                    if (!cultureChecked && !def.allowedCultures.NullOrEmpty() && !def.allowedCultures.Contains(ideo.culture) && !fits)
                    {
                        // Only the culture stands in the way: the kind's own rules, run by vanilla without its culture list, accept the faith.
                        List<CultureDef> cultures = def.allowedCultures;
                        bool vanillaWithoutCulture;
                        try
                        {
                            def.allowedCultures = null;
                            vanillaWithoutCulture = IdeoUtility.CanUseIdeo(def, ideo, new IdeoGenerationParms(def));
                        }
                        finally
                        {
                            def.allowedCultures = cultures;
                        }
                        if (vanillaWithoutCulture && (def.disallowedPrecepts == null || !ideo.PreceptsListForReading.Any(p => def.disallowedPrecepts.Contains(p.def))))
                        {
                            cultureOnly++;
                            Expect(bad, g, Faiths.FaithFits(def, ideo), $"{ideo.name} fails {def.defName} on culture alone and is refused: the culture rule must be ignored");
                            cultureChecked = true;
                        }
                    }
                }
            // A second call is the cached answer.
            if (defs.Count > 0 && ideos.Count > 0) Expect(bad, g, Faiths.FaithFits(defs[0], ideos[0]) == Faiths.FaithFits(defs[0], ideos[0]), "the cached answer differs");
            Expect(bad, g, !Faiths.FaithFits(null, ideos.FirstOrDefault()) && !Faiths.FaithFits(defs.FirstOrDefault(), null), "a null def or faith fits");
            Log.Message(Tag + $"fits: {defs.Count} kinds × {ideos.Count} faiths, {accepted} fit; ritual case {(ritualRefused > 0 ? "checked" : "not found")}, apparel case {(apparelRefused > 0 ? "checked" : "not found")}, culture-only case {(cultureOnly > 0 ? "checked" : "not found")}");
        }

        // ---- Overlay ----

        private static TerritorySource SourceOf(CompSettlementLife s, bool player = false) => new TerritorySource
        {
            obj = s.Settlement,
            objectId = s.Settlement.ID,
            faction = s.Settlement.Faction,
            factionId = s.Settlement.Faction.loadID,
            color = s.Settlement.Faction.Color,
            player = player,
        };

        private static void Overlay(List<string> bad, LivingWorldComponent c)
        {
            const string g = "overlay";
            Expect(bad, g, WorldOverlay.IsImplemented(WorldOverlayMode.Faiths) && WorldOverlay.ImplementedModes.Contains(WorldOverlayMode.Faiths), "the faiths mode is not implemented with the part on");
            Expect(bad, g, WorldOverlay.ModeLabel(WorldOverlayMode.Faiths) != WorldOverlay.ModeLabel(WorldOverlayMode.Off), "the faiths mode reads as off");
            Expect(bad, g, WorldOverlay.MenuEntries().Count == WorldOverlay.ImplementedModes.Count, "the menu does not list every implemented mode");
            // A town with a controlled mix: the shown faith holds until another leads it by the margin.
            CompSettlementLife s = c.activeSettlements.FirstOrDefault(x => Faiths.OwnerFaith(x) != null && x.faithKeys != null);
            Ideo p = s == null ? null : Faiths.OwnerFaith(s);
            Ideo x2 = p == null ? null : Find.IdeoManager.IdeosListForReading.FirstOrDefault(i => i != p && !i.hidden && Faiths.Resolve(i.GetUniqueLoadID()) == i);
            if (s == null || x2 == null)
            {
                Log.Message(Tag + "overlay: no town or only one faith in the world, the picture cases are skipped");
                return;
            }
            float margin = Tuning.T.overlayFaithHysteresis;
            (List<string> keys, List<float> shares) = (s.faithKeys, s.faithShares);
            var table = new Dictionary<int, int>();
            var paint = new FaithPaint(table);
            try
            {
                void Set(float pShare)
                {
                    s.faithKeys = new List<string> { p.GetUniqueLoadID(), x2.GetUniqueLoadID() };
                    s.faithShares = new List<float> { pShare, 1f - pShare };
                }
                TerritorySource src = SourceOf(s);
                Set(0.6f);
                Expect(bad, g, paint.Paint(0, in src, out int group, out Color32 fill, out _, out _) && group == p.id && table[src.objectId] == p.id, $"a town of {p.name} 60/40 is not drawn in its faith (group {group})");
                Expect(bad, g, fill.a == (byte)Mathf.RoundToInt(HeatPaint.FillAlpha * 255f), "the faith's land is not drawn at the heat alpha");
                int changes = FaithPaint.Changes;
                // The challenger leads by 0.05 (less than the margin): nothing is repainted. By 0.15: it is.
                Set(0.5f - 0.025f);
                paint.Paint(0, in src, out group, out _, out _, out _);
                Expect(bad, g, margin > 0.05f && group == p.id && FaithPaint.Changes == changes, $"a challenger leading by 0.05 changed the picture (group {group}, margin {margin})");
                Set(0.5f - 0.075f);
                paint.Paint(0, in src, out group, out _, out _, out _);
                Expect(bad, g, margin <= 0.15f && group == x2.id && FaithPaint.Changes == changes + 1, $"a challenger leading by 0.15 did not change the picture (group {group}, margin {margin})");
                Set(0.5f - 0.075f);
                paint.Paint(0, in src, out group, out _, out _, out _);
                Expect(bad, g, group == x2.id && FaithPaint.Changes == changes + 1, "painting the same picture again counted a change");
                // A colony and a town of no mix are drawn faint, a factionless site not at all.
                TerritorySource colony = SourceOf(s, player: true);
                Expect(bad, g, paint.Paint(0, in colony, out int faintGroup, out Color32 faint, out _, out _) && faint.a < HeatPaint.FillAlpha * 255f && faintGroup != p.id && faintGroup != x2.id, "a colony is not drawn faint");
                // A quest site carries no CompSettlementLife (a town's land is always drawn by its mix, whoever flies the flag): a site is no object of ours.
                TerritorySource site = new TerritorySource { obj = null, objectId = -1, faction = null, factionId = TerritorySource.NoFaction };
                Expect(bad, g, !paint.Paint(0, in site, out _, out _, out _, out _), "a factionless site is drawn");
                // One group per dominant faith across the world's towns.
                var groups = new Dictionary<int, int>();
                var fresh = new FaithPaint(new Dictionary<int, int>());
                foreach (CompSettlementLife town in c.activeSettlements)
                {
                    TerritorySource ts = SourceOf(town);
                    if (!fresh.Paint(0, in ts, out int tg, out _, out _, out _)) continue;
                    if (Faiths.Dominant(town, out Ideo d, out _)) Expect(bad, g, tg == d.id || tg >= 0x40000000, $"{town.Settlement.LabelCap} is in group {tg}, its faith {d.name} is {d.id}");
                    groups[tg] = groups.TryGetValue(tg, out int n) ? n + 1 : 1;
                }
                Log.Message(Tag + $"overlay: {groups.Count} groups over {c.activeSettlements.Count} towns, margin {margin}");
            }
            finally
            {
                (s.faithKeys, s.faithShares) = (keys, shares);
            }
        }

        // ---- Texts ----

        private static void Texts(List<string> bad, LivingWorldComponent c)
        {
            const string g = "texts";
            CompSettlementLife s = c.activeSettlements.FirstOrDefault(x => Faiths.HasMix(x));
            if (s == null) return;
            string line = Faiths.InspectLine(s);
            Faiths.Dominant(s, out Ideo d, out _);
            Expect(bad, g, line != null && line.Contains(d.name) && line.Contains("%"), $"the inspect line '{line}' does not name {d?.name} and its share");
            Expect(bad, g, s.InspectLines().Any(l => l.text.Contains(d.name)), "the town's inspect text does not carry the faith line");
            FactionState fs = c.ExistingStateFor(s.Settlement.Faction);
            string fl = fs == null ? null : Faiths.FactionLine(fs);
            Expect(bad, g, fs == null || (fl != null && fl.Contains(Faiths.OwnerFaith(s).name)), $"the faction line '{fl}' does not name the faction's faith");
            (List<string> keys, List<float> shares) = (s.faithKeys, s.faithShares);
            try
            {
                s.faithKeys = new List<string> { "Ideo_999999" };
                s.faithShares = new List<float> { 1f };
                Expect(bad, g, Faiths.InspectLine(s)?.Contains("LW_Faith_Forgotten".Translate().Resolve()) == true, "a key without an ideo does not read as a forgotten faith");
            }
            finally
            {
                (s.faithKeys, s.faithShares) = (keys, shares);
            }
            Log.Message(Tag + $"texts: {s.Settlement.LabelCap}: {line}; {(fs == null ? "-" : Faiths.FactionLine(fs))}");
        }

        // ---- D2: faith at the colony ----

        /// <summary>A faction that can take minor faiths in a test: its state, its primary faith with the diversity level of it, and the world's faiths it could take up.</summary>
        private sealed class MinorFixture
        {
            public FactionState fs;
            public Ideo primary;
            public int level;
            public readonly List<Ideo> candidates = new List<Ideo>();
        }

        /// <summary>The faiths a faction could take up: shown, not held by it nor the colony, existing (not queued for removal) and fitting its kind.</summary>
        private static void Candidates(FactionState fs, List<Ideo> into)
        {
            into.Clear();
            Faction f = fs.faction;
            foreach (Ideo i in Find.IdeoManager.IdeosListForReading)
                if (i != null && !i.hidden && !f.ideos.Has(i) && !Faiths.PlayerHolds(i) && Faiths.Resolve(Faiths.KeyOf(i)) == i && Faiths.FaithFits(f.def, i)) into.Add(i);
        }

        /// <summary>
        /// For each diversity level found among the factions that could take a faith up, the faction with the most to choose from. With <paramref name="roomLeft"/>
        /// only factions below the maximum of minor faiths we add count (a test that needs one more adoption, not one that has its history's).
        /// </summary>
        private static List<MinorFixture> MinorFixtures(LivingWorldComponent c, bool roomLeft = false)
        {
            var found = new Dictionary<int, MinorFixture>();
            var candidates = new List<Ideo>();
            foreach (FactionState fs in c.factionStates)
            {
                Faction f = fs.faction;
                if (f == null || f.defeated || f.ideos?.PrimaryIdeo == null || f.def.fixedIdeo) continue;
                if (roomLeft && fs.addedMinors.Count >= Tuning.T.minorMax) continue;
                int level = Level(f.ideos.PrimaryIdeo);
                Candidates(fs, candidates);
                if (candidates.Count == 0 || (found.TryGetValue(level, out MinorFixture have) && have.candidates.Count >= candidates.Count)) continue;
                var fx = new MinorFixture { fs = fs, primary = f.ideos.PrimaryIdeo, level = level };
                fx.candidates.AddRange(candidates);
                found[level] = fx;
            }
            return found.Values.OrderBy(x => x.level).ToList();
        }

        /// <summary>What a case may change in the factions' faiths and gets back: every faction's minor faiths, what we added and the aggregate; the towns' mixes when asked.</summary>
        private sealed class FaithSnapshot
        {
            private readonly List<(FactionState fs, List<Ideo> minors, List<string> added, List<string> streak, List<string> held, List<string> keys, List<float> shares)> factions =
                new List<(FactionState, List<Ideo>, List<string>, List<string>, List<string>, List<string>, List<float>)>();
            private readonly List<(CompSettlementLife s, List<string> keys, List<float> shares, string majority, float used)> towns =
                new List<(CompSettlementLife, List<string>, List<float>, string, float)>();
            private readonly int lastId, rooted;
            private readonly LivingWorldComponent c;

            public FaithSnapshot(LivingWorldComponent c, bool withTowns)
            {
                this.c = c;
                lastId = LastEntryId(c);
                rooted = Faiths.StatTookRoot;
                foreach (FactionState fs in c.factionStates)
                {
                    if (fs.faction?.ideos == null) continue;
                    factions.Add((fs, new List<Ideo>(fs.faction.ideos.IdeosMinorListForReading), new List<string>(fs.addedMinors), new List<string>(fs.minorDropStreak),
                        new List<string>(fs.colonyHeldMinors), fs.faithKeys == null ? null : new List<string>(fs.faithKeys), fs.faithShares == null ? null : new List<float>(fs.faithShares)));
                }
                if (withTowns)
                    foreach (CompSettlementLife s in c.activeSettlements)
                        towns.Add((s, s.faithKeys == null ? null : new List<string>(s.faithKeys), s.faithShares == null ? null : new List<float>(s.faithShares), s.faithMajority, s.faithTradeUsed));
            }

            public void Restore()
            {
                foreach ((FactionState fs, List<Ideo> minors, List<string> added, List<string> streak, List<string> held, List<string> keys, List<float> shares) in factions)
                {
                    List<Ideo> live = fs.faction.ideos.IdeosMinorListForReading;
                    live.Clear();
                    live.AddRange(minors);
                    (fs.addedMinors, fs.minorDropStreak, fs.colonyHeldMinors, fs.faithKeys, fs.faithShares) = (added, streak, held, keys, shares);
                }
                foreach ((CompSettlementLife s, List<string> keys, List<float> shares, string majority, float used) in towns)
                    (s.faithKeys, s.faithShares, s.faithMajority, s.faithTradeUsed) = (keys, shares, majority, used);
                Faiths.StatTookRoot = rooted;
                RemoveChronicleAfter(c, lastId);
            }
        }

        /// <summary>
        /// The minor faiths of a faction (<see cref="Faiths.MinorStep"/>), once for each diversity level the world has: no adoption below the share (earlier for
        /// a tolerant faith, never for an intolerant one), adoption at it, with a chronicle entry and no second one; the drop only after two low steps in a row
        /// and only for what we added; the maximum; the colony's faith, a faith queued for removal (with the day's tables still fresh), a hidden one and one the
        /// colony took after we added it; a faith that became the primary; a key that no longer exists; the setting off; and the faction step itself.
        /// Everything is put back.
        /// </summary>
        private static void Minors(List<string> bad, LivingWorldComponent c)
        {
            List<MinorFixture> fixtures = MinorFixtures(c);
            if (fixtures.Count == 0)
            {
                Log.Message(Tag + "minors: no faction has a faith it could take up, skipped");
                return;
            }
            var levels = new List<string>();
            foreach (MinorFixture fx in fixtures)
            {
                var snapshot = new FaithSnapshot(c, withTowns: false);
                int maxBefore = Tuning.T.minorMax;
                bool settingBefore = LivingWorldMod.Stored.faiths;
                try
                {
                    MinorCases(bad, c, fx);
                    levels.Add(DiversityNames[fx.level].Replace("IdeoDiversity_", ""));
                }
                catch (Exception e)
                {
                    bad.Add($"faiths (minors): {fx.fs.Name} ({DiversityNames[fx.level]}): {e.GetType().Name}: {e.Message}");
                }
                finally
                {
                    Tuning.T.minorMax = maxBefore;
                    LivingWorldMod.Stored.faiths = settingBefore;
                    snapshot.Restore();
                }
            }
            Log.Message(Tag + $"minors: cases run for factions under the diversity precepts {string.Join(", ", levels)}");
            Guard(bad, "minors (faction step)", () => MinorsInTheStep(bad, c, fixtures));
            Guard(bad, "minors (fixed ideology)", () => MinorsFixedIdeology(bad, c));
        }

        /// <summary>
        /// A faith that nobody holds, registered with the ideo manager, that the kind can use (null when a few tries make none). The caller removes it. Made under a
        /// pushed random state; the unique id it took stays taken (a reused id would meet the fit cache's entry for the removed faith).
        /// </summary>
        private static Ideo SpareFaith(FactionDef def)
        {
            Rand.PushState(20261114);
            try
            {
                for (int tries = 0; tries < 5; tries++)
                {
                    Ideo ideo = IdeoGenerator.GenerateIdeo(new IdeoGenerationParms(def));
                    if (ideo.hidden || !Faiths.FaithFits(def, ideo)) continue;
                    Find.IdeoManager.Add(ideo);
                    return ideo;
                }
            }
            finally
            {
                Rand.PopState();
            }
            return null;
        }

        private static void MinorCases(List<string> bad, LivingWorldComponent c, MinorFixture fx)
        {
            const string g = "minors";
            LivingWorldTuningDef t = Tuning.T;
            FactionState fs = fx.fs;
            Faction f = fs.faction;
            List<Ideo> minors = f.ideos.IdeosMinorListForReading;
            Ideo p = fx.primary, fi = fx.candidates[0];
            string pKey = Faiths.KeyOf(p), fKey = Faiths.KeyOf(fi);
            string who = $"{f.Name} ({p.name}, {DiversityNames[fx.level].Replace("IdeoDiversity_", "")})";
            float intolerance = DiversityIntolerance[fx.level], threshold = t.minorAdoptShare * Mathf.Min(1f, intolerance);
            int lastId = LastEntryId(c);
            // Fresh: none of the faiths taken up, nothing of ours listed.
            void Reset()
            {
                foreach (Ideo i in fx.candidates) minors.Remove(i);
                fs.addedMinors = new List<string>();
                fs.minorDropStreak = new List<string>();
                fs.colonyHeldMinors = new List<string>();
            }
            // The faction's mix: the others at their shares, the primary faith the rest.
            void Mix(params (Ideo ideo, float share)[] others)
            {
                fs.faithKeys = new List<string> { pKey };
                fs.faithShares = new List<float> { 1f - others.Sum(o => o.share) };
                foreach ((Ideo ideo, float share) in others)
                {
                    fs.faithKeys.Add(Faiths.KeyOf(ideo));
                    fs.faithShares.Add(share);
                }
            }
            void Step() => Faiths.MinorStep(fs);
            bool Has(Ideo i) => minors.Contains(i);
            int Tolerated() => c.chronicle.entries.Count(e => e.id > lastId && e.def == LWChronicleDefOf.LW_FaithTolerated);
            int errors = AutoTest.ErrorCount, maxBefore = t.minorMax;
            // The minor must stay a minor when the primary is intolerant of the others.
            if (intolerance >= 1.5f)
            {
                Reset();
                Mix((fi, 0.5f));
                Step();
                Expect(bad, g, !Has(fi) && fs.addedMinors.Count == 0 && Tolerated() == 0, $"{who}: took up {fi.name} at half its people although its faith is {intolerance}x intolerant");
                return;
            }
            // The adoption share: not below it, at it.
            Reset();
            Mix((fi, threshold * 0.9f));
            Step();
            Expect(bad, g, !Has(fi) && fs.addedMinors.Count == 0, $"{who}: took up {fi.name} at {threshold * 0.9f:P1}, below the adoption share {threshold:P1}");
            Reset();
            Mix((fi, threshold * 1.05f));
            Step();
            Expect(bad, g, Has(fi) && fs.addedMinors.Count == 1 && fs.addedMinors[0] == fKey, $"{who}: did not take up {fi.name} at {threshold * 1.05f:P1} (adoption share {threshold:P1}); minors now {string.Join(",", minors.Select(m => m.name))}, ours [{string.Join(",", fs.addedMinors)}]");
            ChronicleEntry told = c.chronicle.entries.FirstOrDefault(e => e.id > lastId && e.def == LWChronicleDefOf.LW_FaithTolerated);
            Expect(bad, g, Tolerated() == 1 && told != null && told.text.Contains(fi.name) && told.text.Contains(f.Name) && told.factionA == f.loadID, $"{who}: taking up {fi.name} was chronicled {Tolerated()} times ({told?.text})");
            Step();
            Expect(bad, g, minors.Count(m => m == fi) == 1 && fs.addedMinors.Count == 1 && Tolerated() == 1, $"{who}: a second step took {fi.name} up again (listed {minors.Count(m => m == fi)} times, ours {fs.addedMinors.Count}, told {Tolerated()})");
            // Exactly at the adoption share is enough (the rejection is "below", not "at or below"): one more entry, told once.
            int toldBeforeBoundary = Tolerated();
            Reset();
            Mix((fi, threshold));
            Step();
            Expect(bad, g, Has(fi) && fs.addedMinors.SequenceEqual(new[] { fKey }) && Tolerated() == toldBeforeBoundary + 1, $"{who}: {fi.name} at exactly the adoption share ({threshold:P1}) was not taken up (minors now {string.Join(",", minors.Select(m => m.name))}, ours [{string.Join(",", fs.addedMinors)}], told {Tolerated() - toldBeforeBoundary} more)");
            // A tolerant faith takes others up earlier than 0.15.
            if (fx.level > 3)
            {
                float mid = (threshold + t.minorAdoptShare) / 2f;
                Reset();
                Mix((fi, mid));
                Step();
                Expect(bad, g, Has(fi), $"{who}: did not take up {fi.name} at {mid:P1}, above {threshold:P1}, the share its tolerance asks");
            }
            // Let go: only after two steps in a row below the drop share, and what is between the two shares is kept.
            Reset();
            Mix((fi, 0.2f));
            Step();
            Mix((fi, 0.05f));
            Step();
            Expect(bad, g, Has(fi) && fs.minorDropStreak.Contains(fKey), $"{who}: {fi.name} at 5 % was let go after one step (streak [{string.Join(",", fs.minorDropStreak)}])");
            Mix((fi, 0.2f));
            Step();
            Expect(bad, g, Has(fi) && fs.minorDropStreak.Count == 0, $"{who}: the low step of {fi.name} was not forgotten when its share came back");
            Mix((fi, 0.05f));
            Step();
            Expect(bad, g, Has(fi), $"{who}: {fi.name} was let go after one low step following a good one");
            Step();
            Expect(bad, g, !Has(fi) && fs.addedMinors.Count == 0 && fs.minorDropStreak.Count == 0, $"{who}: {fi.name} stayed after two low steps in a row (ours [{string.Join(",", fs.addedMinors)}], streak [{string.Join(",", fs.minorDropStreak)}])");
            Mix((fi, 0.2f));
            Step();
            Mix((fi, t.minorDropShare + 0.01f));
            Step();
            Step();
            Expect(bad, g, Has(fi) && fs.addedMinors.Count == 1, $"{who}: {fi.name} just above the drop share ({t.minorDropShare + 0.01f:P1}) was let go");
            // Exactly at the drop share is kept (the drop is "below", not "at or below"): two steps, still ours and listed, and no streak running.
            Reset();
            Mix((fi, 0.2f));
            Step();
            Mix((fi, t.minorDropShare));
            Step();
            Step();
            Expect(bad, g, Has(fi) && fs.addedMinors.SequenceEqual(new[] { fKey }) && fs.minorDropStreak.Count == 0, $"{who}: {fi.name} at exactly the drop share ({t.minorDropShare:P1}) was let go or got a drop streak over two steps (listed {Has(fi)}, ours [{string.Join(",", fs.addedMinors)}], streak [{string.Join(",", fs.minorDropStreak)}])");
            // A faith the game gave the faction is never touched, however small.
            Ideo vanilla = Find.IdeoManager.IdeosListForReading.FirstOrDefault(i => i != p && i != fi && !f.ideos.Has(i) && !i.hidden);
            if (vanilla != null)
            {
                Reset();
                minors.Add(vanilla);
                Mix((fi, 0.2f));
                Step();
                Step();
                Step();
                Expect(bad, g, Has(vanilla) && !fs.addedMinors.Contains(Faiths.KeyOf(vanilla)), $"{who}: a minor faith the game gave ({vanilla.name}) was let go");
                minors.Remove(vanilla);
            }
            // The maximum: the two with the most people when there are three to choose from (one of two, when the world has no more).
            if (fx.candidates.Count >= 2)
            {
                int cap = Math.Min(2, fx.candidates.Count - 1);
                t.minorMax = cap;
                Reset();
                var shares = new[] { 0.3f, 0.25f, 0.2f };
                Mix(Enumerable.Range(0, cap + 1).Select(i => (fx.candidates[i], shares[i])).Reverse().ToArray());
                Step();
                bool ok = fs.addedMinors.Count == cap;
                for (int i = 0; i <= cap; i++) ok &= Has(fx.candidates[i]) == (i < cap);
                Expect(bad, g, ok, $"{who}: with room for {cap} the faction took {fs.addedMinors.Count} ([{string.Join(",", fs.addedMinors)}]), not the {cap} with the most people");
                t.minorMax = maxBefore;
            }
            else Log.Message(Tag + $"minors: {who}: only one faith to take up, the maximum is not checked");
            // The colony's faith is never taken up (and it is taken up at once when the colony does not hold it).
            FactionIdeosTracker colony = Faction.OfPlayerSilentFail?.ideos;
            if (colony != null && !colony.Has(fi))
            {
                List<Ideo> colonyMinors = colony.IdeosMinorListForReading;
                colonyMinors.Add(fi);
                try
                {
                    Reset();
                    Mix((fi, 0.3f));
                    Step();
                    Expect(bad, g, !Has(fi) && fs.addedMinors.Count == 0, $"{who}: took up {fi.name}, a faith of the colony");
                }
                finally
                {
                    colonyMinors.Remove(fi);
                }
                Step();
                Expect(bad, g, Has(fi), $"{who}: did not take up {fi.name} once the colony let it go (the exclusion was not what stopped it)");
                // A faith we added that the colony then took is not ours to let go.
                colonyMinors.Add(fi);
                try
                {
                    Mix((fi, 0.01f));
                    Step();
                    Step();
                    Expect(bad, g, Has(fi) && fs.addedMinors.Count == 1 && fs.addedMinors[0] == fKey && fs.colonyHeldMinors.SequenceEqual(new[] { fKey }) && fs.minorDropStreak.Count == 0,
                        $"{who}: {fi.name}, taken by the colony after we added it, was let go or is not kept with its mark (ours [{string.Join(",", fs.addedMinors)}], marked [{string.Join(",", fs.colonyHeldMinors)}])");
                }
                finally
                {
                    colonyMinors.Remove(fi);
                }
            }
            else Log.Message(Tag + $"minors: {who}: the colony has no minor faith list or holds {fi.name}, its cases are skipped");
            // Colony-held minors (rev 2.2): the colony's hold is a test override, so no real colonist is needed.
            Func<Ideo, bool> holdsBefore = Faiths.TestPlayerHolds;
            bool colonyHolds = false;
            Faiths.TestPlayerHolds = i => i == fi && colonyHolds;
            try
            {
                // (a) Added, then held by the colony: it stays in the minors and in our list with the mark, and counts toward the maximum.
                Reset();
                Mix((fi, 0.3f));
                Step();
                Expect(bad, g, Has(fi) && fs.addedMinors.Count == 1 && fs.colonyHeldMinors.Count == 0, $"{who}: held-minor case: {fi.name} was not taken up first (ours [{string.Join(",", fs.addedMinors)}], marked [{string.Join(",", fs.colonyHeldMinors)}])");
                colonyHolds = true;
                Step();
                Expect(bad, g, Has(fi) && fs.addedMinors.SequenceEqual(new[] { fKey }) && fs.colonyHeldMinors.SequenceEqual(new[] { fKey }),
                    $"{who}: {fi.name}, held by the colony after we added it, is not kept with its mark (listed {Has(fi)}, ours [{string.Join(",", fs.addedMinors)}], marked [{string.Join(",", fs.colonyHeldMinors)}])");
                if (fx.candidates.Count >= 2)
                {
                    Ideo other = fx.candidates[1];
                    t.minorMax = 1;
                    Mix((fi, 0.3f), (other, 0.25f));
                    Step();
                    Expect(bad, g, !Has(other) && fs.addedMinors.Count == 1, $"{who}: with room for one and {fi.name} held by the colony the faction took up {other.name} as well (ours [{string.Join(",", fs.addedMinors)}])");
                    t.minorMax = maxBefore;
                }
                else Log.Message(Tag + $"minors: {who}: only one faith to take up, the held faith's count toward the maximum is not checked");
                // (b) While marked, a share far below the drop share for several steps does not let it go, and no streak runs.
                Mix((fi, 0.01f));
                for (int i = 0; i < 4; i++) Step();
                Expect(bad, g, Has(fi) && fs.addedMinors.Count == 1 && fs.colonyHeldMinors.Count == 1 && fs.minorDropStreak.Count == 0,
                    $"{who}: {fi.name} at 1 % was let go or got a drop streak while the colony holds it (ours [{string.Join(",", fs.addedMinors)}], streak [{string.Join(",", fs.minorDropStreak)}])");
                // (c) Once the colony lets go the mark goes, and the usual rule applies: below the drop share on two steps in a row.
                colonyHolds = false;
                Step();
                Expect(bad, g, Has(fi) && fs.colonyHeldMinors.Count == 0 && fs.minorDropStreak.Contains(fKey),
                    $"{who}: the first step after the colony let go of {fi.name} did not take the mark off and start the streak (marked [{string.Join(",", fs.colonyHeldMinors)}], streak [{string.Join(",", fs.minorDropStreak)}])");
                Step();
                Expect(bad, g, !Has(fi) && fs.addedMinors.Count == 0 && fs.minorDropStreak.Count == 0 && fs.colonyHeldMinors.Count == 0,
                    $"{who}: {fi.name} stayed after the colony let go of it and two low steps (ours [{string.Join(",", fs.addedMinors)}])");
                // The streak does not carry over from before the hold: one low step without it starts the streak, a held step clears it (Faiths.MinorStep's held
                // branch), and after the release one low step starts it again instead of dropping the faith.
                Reset();
                Mix((fi, 0.3f));
                Step();
                Mix((fi, 0.01f));
                Step();
                Expect(bad, g, Has(fi) && fs.minorDropStreak.Contains(fKey), $"{who}: {fi.name} did not start a drop streak on a low step before the hold (streak [{string.Join(",", fs.minorDropStreak)}])");
                colonyHolds = true;
                Step();
                Expect(bad, g, Has(fi) && fs.minorDropStreak.Count == 0, $"{who}: the streak of {fi.name} was not cleared by a step while the colony holds it (streak [{string.Join(",", fs.minorDropStreak)}])");
                colonyHolds = false;
                Step();
                Expect(bad, g, Has(fi) && fs.addedMinors.Count == 1, $"{who}: {fi.name} was let go on the first low step after the colony let go of it (the streak from before the hold carried over)");
            }
            finally
            {
                Faiths.TestPlayerHolds = holdsBefore;
                t.minorMax = maxBefore;
            }
            // A faith queued for removal is never taken up. The day's tables are fresh (the faith still resolves from them): only the live queue stops it.
            List<Ideo> queue = Faiths.TestRemovalQueue();
            if (queue != null)
            {
                Reset();
                Mix((fi, 0.3f));
                Faiths.Resolve(fKey);
                int toldBefore = Tolerated();
                queue.Add(fi);
                try
                {
                    Step();
                    Expect(bad, g, !Has(fi) && fs.addedMinors.Count == 0 && Tolerated() == toldBefore, $"{who}: took up {fi.name} while the ideo manager had it queued for removal");
                }
                finally
                {
                    queue.Remove(fi);
                }
                // Only what the step and the queue edit log at once: vanilla's "contains ideo ... which was removed" comes from the ideo manager's tick, which does not run here.
                Expect(bad, g, AutoTest.ErrorCount == errors, $"{who}: an error was logged synchronously by the removal queue case");
                Step();
                Expect(bad, g, Has(fi), $"{who}: did not take up {fi.name} once it was out of the removal queue (the queue was not what stopped it)");
            }
            // A faith the ideo manager no longer lists is never taken up, though the day's tables still resolve it: its tick removed the faith (and drained its
            // queue entry, so the removal queue does not tell) and only the manager's list does. A faith of its own, so that no faction loses a real primary.
            Ideo spare = SpareFaith(f.def);
            if (spare != null)
            {
                string spareKey = Faiths.KeyOf(spare);
                int removalErrors = AutoTest.ErrorCount;
                try
                {
                    Faiths.TestInvalidate();
                    Expect(bad, g, Faiths.Resolve(spareKey) == spare, $"{who}: the spare faith {spare.name} does not resolve once registered (the removal case cannot tell)");
                    // Control: registered, it is taken up like any other.
                    Reset();
                    Mix((spare, 0.3f));
                    Step();
                    Expect(bad, g, Has(spare) && fs.addedMinors.SequenceEqual(new[] { spareKey }), $"{who}: did not take up the registered spare faith {spare.name} (the removal case cannot tell)");
                    minors.Remove(spare);
                    Reset();
                    Find.IdeoManager.Remove(spare);
                    int toldBeforeRemoved = Tolerated();
                    Expect(bad, g, Faiths.Resolve(spareKey) == spare, $"{who}: the day's tables dropped the spare faith {spare.name} with the manager (the cached-resolution case cannot tell)");
                    Mix((spare, 0.3f));
                    Step();
                    Expect(bad, g, !Has(spare) && fs.addedMinors.Count == 0 && Tolerated() == toldBeforeRemoved, $"{who}: took up {spare.name} (still resolved from the day's tables) after the ideo manager removed it (minors now {string.Join(",", minors.Select(m => m.name))}, ours [{string.Join(",", fs.addedMinors)}], told {Tolerated() - toldBeforeRemoved} more)");
                    Expect(bad, g, AutoTest.ErrorCount == removalErrors, $"{who}: an error was logged by the removed-faith case");
                }
                finally
                {
                    minors.Remove(spare);
                    if (Find.IdeoManager.IdeosListForReading.Contains(spare)) Find.IdeoManager.Remove(spare);
                    Faiths.TestInvalidate();
                }
            }
            else Log.Message(Tag + $"minors: {who}: no faith of its own that the faction's kind can use could be made, the case of a faith the manager removed is skipped");
            // A hidden faith is never taken up.
            bool wasHidden = fi.hidden;
            fi.hidden = true;
            try
            {
                Reset();
                Mix((fi, 0.3f));
                Step();
                Expect(bad, g, !Has(fi), $"{who}: took up {fi.name}, a hidden faith");
            }
            finally
            {
                fi.hidden = wasHidden;
            }
            // What became the faction's primary faith leaves its minors and our list; a key whose faith is gone leaves our list.
            Reset();
            fs.addedMinors.Add(pKey);
            minors.Add(p);
            Mix();
            Step();
            Expect(bad, g, !minors.Contains(p) && fs.addedMinors.Count == 0, $"{who}: the primary faith stayed among the minors we added");
            Reset();
            fs.addedMinors.Add("Ideo_999999");
            fs.minorDropStreak.Add("Ideo_999999");
            Mix();
            Step();
            Expect(bad, g, fs.addedMinors.Count == 0 && fs.minorDropStreak.Count == 0, $"{who}: a faith that no longer exists stayed in our list ([{string.Join(",", fs.addedMinors)}])");
            // The setting off: nothing is taken up.
            LivingWorldMod.Stored.faiths = false;
            try
            {
                Reset();
                Mix((fi, 0.3f));
                Step();
                Expect(bad, g, !Has(fi) && fs.addedMinors.Count == 0, $"{who}: took up {fi.name} with the faiths setting off");
            }
            finally
            {
                LivingWorldMod.Stored.faiths = true;
            }
        }

        /// <summary>The faction step does it: towns of a faction that mostly follow a faith it does not hold, one step of the whole faith part, and the faith is a minor of the faction.</summary>
        private static void MinorsInTheStep(List<string> bad, LivingWorldComponent c, List<MinorFixture> fixtures)
        {
            const string g = "minors (faction step)";
            MinorFixture fx = fixtures.FirstOrDefault(x => DiversityIntolerance[x.level] < 1.5f && x.fs.settlements.Any(s => s.Active && s.Settlement.Faction == x.fs.faction));
            if (fx == null)
            {
                Log.Message(Tag + "minors (faction step): no faction with towns and a tolerant enough faith, skipped");
                return;
            }
            FactionState fs = fx.fs;
            Faction f = fs.faction;
            Ideo fi = fx.candidates[0];
            string pKey = Faiths.KeyOf(fx.primary), fKey = Faiths.KeyOf(fi);
            var snapshot = new FaithSnapshot(c, withTowns: true);
            bool all = Faiths.TestStepAll;
            try
            {
                foreach (CompSettlementLife s in fs.settlements)
                {
                    if (!s.Active || s.Settlement.Faction != f) continue;
                    s.faithKeys = new List<string> { pKey, fKey };
                    s.faithShares = new List<float> { 0.7f, 0.3f };
                    s.faithMajority = null;
                }
                foreach (Ideo i in fx.candidates) f.ideos.IdeosMinorListForReading.Remove(i);
                fs.addedMinors = new List<string>();
                fs.minorDropStreak = new List<string>();
                Faiths.TestStepAll = true;
                Faiths.DailyStep(c, 1f);
                Expect(bad, g, f.ideos.IdeosMinorListForReading.Contains(fi) && fs.addedMinors.Contains(fKey), $"{f.Name}: its towns follow {fi.name} for 30 % and one faith step did not make it a minor faith of the faction ([{string.Join(",", fs.addedMinors)}])");
                Log.Message(Tag + $"minors (faction step): {f.Name} took up {fi.name} in the daily step");
            }
            finally
            {
                Faiths.TestStepAll = all;
                snapshot.Restore();
            }
        }

        /// <summary>A kind whose ideology is fixed takes no other faith, whatever its people follow.</summary>
        private static void MinorsFixedIdeology(List<string> bad, LivingWorldComponent c)
        {
            const string g = "minors (fixed ideology)";
            foreach (FactionState fs in c.factionStates)
            {
                Faction f = fs.faction;
                if (f == null || f.defeated || !f.def.fixedIdeo || f.ideos?.PrimaryIdeo == null) continue;
                Ideo fi = Find.IdeoManager.IdeosListForReading.FirstOrDefault(i => !i.hidden && !f.ideos.Has(i) && !Faiths.PlayerHolds(i) && Faiths.FaithFits(f.def, i));
                if (fi == null) continue;
                var snapshot = new FaithSnapshot(c, withTowns: false);
                try
                {
                    fs.faithKeys = new List<string> { Faiths.KeyOf(f.ideos.PrimaryIdeo), Faiths.KeyOf(fi) };
                    fs.faithShares = new List<float> { 0.5f, 0.5f };
                    Faiths.MinorStep(fs);
                    Expect(bad, g, !f.ideos.Has(fi) && fs.addedMinors.Count == 0, $"{f.Name}: a kind with a fixed ideology took up {fi.name}");
                    Log.Message(Tag + $"minors (fixed ideology): {f.Name} took up nothing");
                    return;
                }
                finally
                {
                    snapshot.Restore();
                }
            }
            Log.Message(Tag + "minors (fixed ideology): no faction of a kind with a fixed ideology and a faith that fits it, skipped");
        }

        /// <summary>The town and the faiths a generation case works with: an active town whose owner could take another faith up, and the kind of pawn it makes.</summary>
        private sealed class TownFixture
        {
            public CompSettlementLife town;
            public Faction owner;
            public Ideo p, f;
            public PawnKindDef kind;
        }

        private static TownFixture FindTownFixture(LivingWorldComponent c, bool forMap)
        {
            var candidates = new List<Ideo>();
            TownFixture best = null;
            foreach (CompSettlementLife s in c.activeSettlements)
            {
                // A map wants the largest town (the most defenders to count); the other cases take the first.
                if (best != null && (!forMap || s.population <= best.town.population)) continue;
                Faction owner = s.Settlement.Faction;
                if (owner == null || owner == Faction.OfEmpire || owner.ideos?.PrimaryIdeo == null || c.ExistingStateFor(owner) is not FactionState fs) continue;
                if (forMap && (SettlementOps.Protected(s.Settlement) || c.roots.Exists(r => r.settlementId == s.Settlement.ID))) continue;
                Candidates(fs, candidates);
                if (candidates.Count == 0) continue;
                PawnKindDef kind = owner.def.pawnGroupMakers?.Where(m => m.options != null).SelectMany(m => m.options).Select(o => o.kind).FirstOrDefault(k => k?.RaceProps?.Humanlike == true && !k.preventIdeo);
                if (kind == null) continue;
                best = new TownFixture { town = s, owner = owner, p = owner.ideos.PrimaryIdeo, f = candidates[0], kind = kind };
            }
            return best;
        }

        private static PawnGenerationRequest TownRequest(TownFixture fx, Faction faction) =>
            new PawnGenerationRequest(fx.kind, faction, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true, canGeneratePawnRelations: false);

        /// <summary>
        /// The scope's lookup (<see cref="TownMixScope.For"/>): nothing when no scope is set, the map's town for its owner only, the scope's origin before the
        /// map's town, a new scope instance read afresh (no stale town), an origin that is no town leaving the map's town, and the finalizer of the town's gen
        /// step clearing the map's town (also with an exception in flight).
        /// </summary>
        private static void Scope(List<string> bad, LivingWorldComponent c)
        {
            const string g = "town scope";
            CompSettlementLife a = null, b = null;
            foreach (CompSettlementLife s in c.activeSettlements)
            {
                if (s.Settlement.Faction == null) continue;
                if (a == null) a = s;
                else if (s.Settlement.Faction != a.Settlement.Faction)
                {
                    b = s;
                    break;
                }
            }
            if (b == null)
            {
                Log.Message(Tag + "town scope: no two towns of different factions, skipped");
                return;
            }
            Faction fa = a.Settlement.Faction, fb = b.Settlement.Faction;
            (CompSettlementLife map, IncidentContext scope) = (TownMixScope.MapTown, Bridge.Scope);
            try
            {
                TownMixScope.MapTown = null;
                Bridge.Scope = null;
                Expect(bad, g, TownMixScope.For(fa) == null, "a town is in scope with no scope set");
                TownMixScope.MapTown = a;
                Expect(bad, g, TownMixScope.For(fa) == a, "the map's town is not in scope for its owner");
                Expect(bad, g, TownMixScope.For(fb) == null && TownMixScope.For(null) == null, "the map's town is in scope for a faction that does not own it, or for none");
                Bridge.Scope = new IncidentContext { originId = b.Settlement.ID };
                Expect(bad, g, TownMixScope.For(fb) == b, "the origin of the bridge's scope is not in scope for its owner");
                Expect(bad, g, TownMixScope.For(fa) == null, "the map's town was used although the bridge's scope has an origin");
                Bridge.Scope = new IncidentContext { originId = a.Settlement.ID };
                Expect(bad, g, TownMixScope.For(fa) == a && TownMixScope.For(fb) == null, "a new scope still names the origin of the one before it");
                TownMixScope.MapTown = null;
                Bridge.Scope = new IncidentContext { originId = -1 };
                Expect(bad, g, TownMixScope.For(fa) == null, "a scope whose origin is no town has a town");
                TownMixScope.MapTown = a;
                Expect(bad, g, TownMixScope.For(fa) == a, "an origin that is no town hid the map's town");
                Bridge.Scope = null;
                var thrown = new InvalidOperationException("test");
                Expect(bad, g, Patch_GenStep_Settlement_ScatterAt.Finalizer(thrown, __state: true) == thrown && TownMixScope.MapTown == null, "the gen step's finalizer did not clear the map's town, or swallowed the exception");
                TownMixScope.MapTown = a;
                TownMixScope.ResetStatics();
                Expect(bad, g, TownMixScope.MapTown == null && TownMixScope.For(fa) == null, "a new world left a scope behind");
            }
            finally
            {
                (TownMixScope.MapTown, Bridge.Scope) = (map, scope);
            }
        }

        /// <summary>
        /// Pawns generated inside a town's scope carry the town's faiths in proportion to its mix and only faiths the faction holds; nothing changes outside a
        /// scope, for another faction's request, a request that names a faith or wants none, a kind with none, a baby, a pawn that is not a person, a setting that
        /// is off or a mix without a faith the faction holds. One real group from the group maker shows both faiths. (Every pawn is made new, so what the
        /// request says is what the pawn gets: a world pawn that is redressed keeps its faith only in the same faction.)
        /// </summary>
        private static void TownGeneration(List<string> bad, LivingWorldComponent c)
        {
            const string g = "town generation";
            TownFixture fx = FindTownFixture(c, forMap: false);
            if (fx == null)
            {
                Log.Message(Tag + "town generation: no town whose owner could take another faith up, skipped");
                return;
            }
            CompSettlementLife town = fx.town;
            FactionIdeosTracker tracker = fx.owner.ideos;
            List<Ideo> minors = tracker.IdeosMinorListForReading;
            string pKey = Faiths.KeyOf(fx.p), fKey = Faiths.KeyOf(fx.f);
            (List<string> keys, List<float> shares, CompSettlementLife map) = (town.faithKeys, town.faithShares, TownMixScope.MapTown);
            var savedMinors = new List<Ideo>(minors);
            bool freshWasOn = Patch_PawnGenerator_FreshUnrelated.On, settingBefore = LivingWorldMod.Stored.faiths;
            var made = new List<Pawn>();
            int errors = AutoTest.ErrorCount;
            (int p, int f, int other) Count(int n)
            {
                int first = 0, second = 0, rest = 0;
                for (int i = 0; i < n; i++)
                {
                    Pawn pawn = PawnGenerator.GeneratePawn(TownRequest(fx, fx.owner));
                    made.Add(pawn);
                    Ideo ideo = pawn.ideo?.Ideo;
                    if (ideo == fx.p) first++;
                    else if (ideo == fx.f) second++;
                    else rest++;
                }
                return (first, second, rest);
            }
            // Whether the patch gave this request a faith (the prefix only: no pawn is made), and which.
            Ideo Given(PawnGenerationRequest request, out bool changed)
            {
                int before = Patch_PawnGenerator_TownFaith.Applied;
                Patch_PawnGenerator_TownFaith.Prefix(ref request);
                changed = Patch_PawnGenerator_TownFaith.Applied != before;
                return request.FixedIdeo;
            }
            try
            {
                if (!Patch_PawnGenerator_FreshUnrelated.On) Patch_PawnGenerator_FreshUnrelated.Enable();
                town.faithKeys = new List<string> { pKey, fKey };
                town.faithShares = new List<float> { 0.5f, 0.5f };
                if (!minors.Contains(fx.f)) minors.Add(fx.f);
                TownMixScope.MapTown = town;
                // In proportion: 60 pawns of a town that is half and half.
                int applied0 = Patch_PawnGenerator_TownFaith.Applied;
                (int cp, int cf, int co) = Count(60);
                Expect(bad, g, Patch_PawnGenerator_TownFaith.Applied - applied0 == 60, $"the patch gave {Patch_PawnGenerator_TownFaith.Applied - applied0} of 60 requests in the town's scope a faith");
                Expect(bad, g, cp >= 15 && cf >= 15 && co == 0, $"60 pawns of a town half {fx.p.name} and half {fx.f.name} followed {fx.p.name} {cp} times, {fx.f.name} {cf} times, another faith {co} times");
                (int firstCount, int secondCount) = (cp, cf);
                // A faith the faction does not hold is not drawn, however large its share.
                minors.Remove(fx.f);
                applied0 = Patch_PawnGenerator_TownFaith.Applied;
                (cp, cf, co) = Count(30);
                Expect(bad, g, Patch_PawnGenerator_TownFaith.Applied - applied0 == 30 && cp == 30, $"with {fx.f.name} not held by the faction, 30 pawns followed {fx.p.name} {cp} times, {fx.f.name} {cf} times, another faith {co} times (the patch gave {Patch_PawnGenerator_TownFaith.Applied - applied0})");
                // No scope: nothing is changed (vanilla draws among the faction's faiths).
                minors.Add(fx.f);
                TownMixScope.MapTown = null;
                applied0 = Patch_PawnGenerator_TownFaith.Applied;
                (cp, cf, co) = Count(20);
                Expect(bad, g, Patch_PawnGenerator_TownFaith.Applied == applied0, $"outside a scope the patch gave {Patch_PawnGenerator_TownFaith.Applied - applied0} requests a faith");
                TownMixScope.MapTown = town;
                // One request in scope gets a faith; each of these differs from it in one thing and gets none.
                Ideo given = Given(TownRequest(fx, fx.owner), out bool plain);
                Expect(bad, g, plain && (given == fx.p || given == fx.f), "a plain request in the town's scope was not given one of its faiths");
                Faction other = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(x => x != fx.owner && !x.IsPlayer && x.ideos != null);
                if (other != null)
                {
                    Given(TownRequest(fx, other), out bool applied);
                    Expect(bad, g, !applied, "a request for another faction than the town's owner was given a faith");
                }
                Given(TownRequest(fx, null), out bool noFaction);
                Expect(bad, g, !noFaction, "a request with no faction was given a faith");
                PawnGenerationRequest named = TownRequest(fx, fx.owner);
                named.FixedIdeo = fx.f;
                Expect(bad, g, Given(named, out bool kept) == fx.f && !kept, "a request that names a faith was changed");
                PawnGenerationRequest none = TownRequest(fx, fx.owner);
                none.ForceNoIdeo = true;
                Given(none, out bool forbidden);
                Expect(bad, g, !forbidden, "a request that wants no faith was given one");
                foreach (DevelopmentalStage stage in new[] { DevelopmentalStage.Baby, DevelopmentalStage.Newborn })
                {
                    PawnGenerationRequest baby = TownRequest(fx, fx.owner);
                    baby.AllowedDevelopmentalStages = stage;
                    Expect(bad, g, Given(baby, out bool babyApplied) == null && !babyApplied, $"a request for a {stage} was given a faith");
                }
                PawnGenerationRequest player = TownRequest(fx, fx.owner);
                player.Context = PawnGenerationContext.PlayerStarter;
                Given(player, out bool starter);
                Expect(bad, g, !starter, "a request of another context than NonPlayer was given a faith");
                bool prevented = fx.kind.preventIdeo;
                fx.kind.preventIdeo = true;
                try
                {
                    Given(TownRequest(fx, fx.owner), out bool preventedApplied);
                    Expect(bad, g, !preventedApplied, "a request for a kind that has no ideology was given a faith");
                }
                finally
                {
                    fx.kind.preventIdeo = prevented;
                }
                PawnKindDef animal = DefDatabase<PawnKindDef>.AllDefsListForReading.FirstOrDefault(k => k.RaceProps != null && !k.RaceProps.Humanlike);
                if (animal != null)
                {
                    Given(new PawnGenerationRequest(animal, fx.owner, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true), out bool animalApplied);
                    Expect(bad, g, !animalApplied, "a request for an animal was given a faith");
                }
                // A mix none of whose faiths the faction holds draws nothing (the faith is one that resolves, so only the "held" test stops it); the setting off draws nothing.
                minors.Remove(fx.f);
                try
                {
                    town.faithKeys = new List<string> { fKey };
                    town.faithShares = new List<float> { 1f };
                    Given(TownRequest(fx, fx.owner), out bool unheld);
                    Expect(bad, g, !unheld && Faiths.Resolve(fKey) == fx.f && !tracker.Has(fx.f), $"a mix of {fx.f.name} alone, a faith the faction does not hold, gave a request a faith (resolves {Faiths.Resolve(fKey) == fx.f}, held {tracker.Has(fx.f)})");
                }
                finally
                {
                    minors.Add(fx.f);
                }
                town.faithKeys = new List<string> { pKey, fKey };
                town.faithShares = new List<float> { 0.5f, 0.5f };
                LivingWorldMod.Stored.faiths = false;
                try
                {
                    Given(TownRequest(fx, fx.owner), out bool off);
                    Expect(bad, g, !off, "a request was given a faith with the faiths setting off");
                }
                finally
                {
                    LivingWorldMod.Stored.faiths = settingBefore;
                }
                // A request that wants no faith, made for real: no pawn trouble, nothing given.
                applied0 = Patch_PawnGenerator_TownFaith.Applied;
                PawnGenerationRequest real = TownRequest(fx, fx.owner);
                real.ForceNoIdeo = true;
                made.Add(PawnGenerator.GeneratePawn(real));
                Expect(bad, g, Patch_PawnGenerator_TownFaith.Applied == applied0, "a request that wants no faith was given one when the pawn was made");
                // One real group from the group maker (the raid path's generator), made new: both faiths are in it.
                float points = 2500f;
                if (PawnGroupMakerUtility.CanGenerateAnyNormalGroup(fx.owner, points))
                {
                    applied0 = Patch_PawnGenerator_TownFaith.Applied;
                    int gp = 0, gf = 0, people = 0;
                    for (int round = 0; round < 3 && people < 12; round++)
                    {
                        var parms = new PawnGroupMakerParms { groupKind = PawnGroupKindDefOf.Combat, faction = fx.owner, points = points, tile = town.Settlement.Tile };
                        foreach (Pawn pawn in PawnGroupMakerUtility.GeneratePawns(parms, warnOnZeroResults: false).ToList())
                        {
                            made.Add(pawn);
                            if (!pawn.RaceProps.Humanlike || pawn.ideo == null || pawn.kindDef.preventIdeo) continue;
                            people++;
                            if (pawn.ideo.Ideo == fx.p) gp++;
                            else if (pawn.ideo.Ideo == fx.f) gf++;
                        }
                    }
                    if (people < 8) Log.Message(Tag + $"town generation: the group maker gave only {people} people, the group case is skipped");
                    else
                    {
                        Expect(bad, g, Patch_PawnGenerator_TownFaith.Applied - applied0 >= people, $"the patch gave {Patch_PawnGenerator_TownFaith.Applied - applied0} requests of a real group of {people} people a faith");
                        Expect(bad, g, gp >= 1 && gf >= 1, $"a real group of {people} people from a town half {fx.p.name} and half {fx.f.name} had {gp} of the first and {gf} of the second");
                    }
                    Log.Message(Tag + $"town generation: a real group of {people}: {gp} {fx.p.name}, {gf} {fx.f.name}");
                }
                else Log.Message(Tag + "town generation: the owner makes no combat group at 2500 points, the group case is skipped");
                Log.Message(Tag + $"town generation: {town.Settlement.LabelCap} ({fx.owner.Name}): 60 pawns in its scope, {firstCount} {fx.p.name} and {secondCount} {fx.f.name}");
            }
            finally
            {
                (town.faithKeys, town.faithShares) = (keys, shares);
                TownMixScope.MapTown = map;
                LivingWorldMod.Stored.faiths = settingBefore;
                minors.Clear();
                minors.AddRange(savedMinors);
                if (!freshWasOn) Patch_PawnGenerator_FreshUnrelated.Disable();
                foreach (Pawn pawn in made)
                    if (pawn != null && !pawn.Discarded) pawn.Discard(silentlyRemoveReferences: true);
            }
            Expect(bad, g, AutoTest.ErrorCount == errors, $"{AutoTest.ErrorCount - errors} errors were logged while pawns were made in the town's scope");
        }

        /// <summary>
        /// A town's own map made with its scope: the defenders follow the town's mix (a town that is nine tenths a faith the faction holds as a minor gives it
        /// to most of them, where vanilla would give it to one in five), with the town maps setting on and off (the scope does not depend on it), and the scope
        /// is gone after the generation.
        /// </summary>
        private static void TownMapGeneration(List<string> bad, LivingWorldComponent c)
        {
            const string g = "town map generation";
            TownFixture fx = FindTownFixture(c, forMap: true);
            if (fx == null)
            {
                Log.Message(Tag + "town map generation: no town for a map whose owner could take another faith up, skipped");
                return;
            }
            CompSettlementLife town = fx.town;
            Settlement settlement = town.Settlement;
            List<Ideo> minors = fx.owner.ideos.IdeosMinorListForReading;
            var savedMinors = new List<Ideo>(minors);
            (List<string> keys, List<float> shares) = (town.faithKeys, town.faithShares);
            LivingWorldSettings stored = LivingWorldMod.Stored;
            bool mapsBefore = stored.townMaps, freshWasOn = Patch_PawnGenerator_FreshUnrelated.On;
            try
            {
                if (!Patch_PawnGenerator_FreshUnrelated.On) Patch_PawnGenerator_FreshUnrelated.Enable();
                if (!minors.Contains(fx.f)) minors.Add(fx.f);
                town.faithKeys = new List<string> { Faiths.KeyOf(fx.p), Faiths.KeyOf(fx.f) };
                town.faithShares = new List<float> { 0.1f, 0.9f };
                foreach (bool maps in new[] { true, false })
                {
                    stored.townMaps = maps;
                    TownMapChecks.PawnBaseline baseline = TownMapChecks.PawnBaseline.Take();
                    var made = new List<Pawn>();
                    Map map = null;
                    int applied0 = Patch_PawnGenerator_TownFaith.Applied, errors = AutoTest.ErrorCount, people = 0, followers = 0;
                    try
                    {
                        map = GetOrGenerateMapUtility.GetOrGenerateMap(settlement.Tile, new IntVec3(150, 1, 150), null);
                        LongEventDrain.Drain("faiths"); // v0.4 s13 round2: the burst has no frames; pump what the map queued
                        if (map == null)
                        {
                            bad.Add($"faiths ({g}): the map of {settlement.LabelCap} was not made");
                            continue;
                        }
                        foreach (Pawn pawn in map.mapPawns.AllPawnsSpawned)
                        {
                            if (pawn.Faction != fx.owner) continue;
                            made.Add(pawn);
                            if (!pawn.RaceProps.Humanlike || pawn.ideo == null || pawn.kindDef.preventIdeo) continue;
                            people++;
                            if (pawn.ideo.Ideo == fx.f) followers++;
                        }
                    }
                    finally
                    {
                        TownMapChecks.Dispose(map, settlement, baseline, made);
                    }
                    Expect(bad, g, TownMixScope.MapTown == null, $"the map's town was still in scope after the map of {settlement.LabelCap} was made");
                    Expect(bad, g, AutoTest.ErrorCount == errors, $"{AutoTest.ErrorCount - errors} errors were logged while the map of {settlement.LabelCap} was made");
                    if (people < 10)
                    {
                        Log.Message(Tag + $"town map generation: the map of {settlement.LabelCap} (town maps {(maps ? "on" : "off")}) had {people} defenders, too few to judge");
                        continue;
                    }
                    Expect(bad, g, Patch_PawnGenerator_TownFaith.Applied - applied0 >= people, $"the patch gave {Patch_PawnGenerator_TownFaith.Applied - applied0} requests a faith for {people} defenders (town maps {(maps ? "on" : "off")})");
                    Expect(bad, g, followers * 2 > people, $"{followers} of {people} defenders of a town nine tenths {fx.f.name} followed it (town maps {(maps ? "on" : "off")}); vanilla would give it to one in five");
                    Log.Message(Tag + $"town map generation: {settlement.LabelCap} (town maps {(maps ? "on" : "off")}): {followers} of {people} defenders follow {fx.f.name}");
                }
            }
            finally
            {
                stored.townMaps = mapsBefore;
                (town.faithKeys, town.faithShares) = (keys, shares);
                minors.Clear();
                minors.AddRange(savedMinors);
                if (!freshWasOn) Patch_PawnGenerator_FreshUnrelated.Disable();
            }
        }

        // ---- Plan faithsremoval: the saves for tools/removal-check.sh ----

        /// <summary>
        /// At the end of the run, the saves the removal check loads in a game without the mod: a world in which a faction holds a minor faith we added, once
        /// not prepared for removal and once prepared, each with a sidecar file naming the faction and the faith, and the same world before the adoption (both ways,
        /// without a sidecar file) as the baseline of load errors. Without the mod the faction must still hold
        /// it, with no duplicate, no null and no faith the ideo manager does not know (tools/removal-probe).
        /// </summary>
        private static IEnumerable<string> RemovalSaves()
        {
            var bad = new List<string>();
            try
            {
                LivingWorldComponent comp = LivingWorldComponent.Instance;
                if (!Dlc.Faiths)
                {
                    bad.Add("faiths removal: the faith part is off in this game (needs Ideology, not classic mode, the setting on)");
                    return bad;
                }
                comp.RebuildIndexes(seedMissing: true);
                // A faction that already holds the most minors we add (its history's) would not take another one: the minors it holds stay as vanilla data.
                MinorFixture fx = MinorFixtures(comp, roomLeft: true).FirstOrDefault(x => DiversityIntolerance[x.level] < 1.5f);
                if (fx == null)
                {
                    bad.Add("faiths removal: no faction in this world, below the maximum of minor faiths we add, can take a faith up");
                    return bad;
                }
                FactionState fs = fx.fs;
                Ideo fi = fx.candidates[0];
                fs.faithKeys = new List<string> { Faiths.KeyOf(fx.primary), Faiths.KeyOf(fi) };
                fs.faithShares = new List<float> { 0.7f, 0.3f };
                // The baseline of load errors for this run's own saves (the same world before the adoption): the check compares within the run, not with
                // the saves of another run that may hold other types of the mod. One preparation only: the raw pair is unprepared, the prepared pair follows it.
                foreach (WorldParty p in WorldParty.All.ToArray()) p.Destroy(); // none of the world's parties are in the unprepared fixture
                GameDataSaveLoader.SaveGame("LW-faiths-baseline-raw");
                Faiths.MinorStep(fs);
                if (!fs.addedMinors.Contains(Faiths.KeyOf(fi)) || !fs.faction.ideos.IdeosMinorListForReading.Contains(fi))
                {
                    bad.Add($"faiths removal: {fs.Name} did not take up {fi.name}");
                    return bad;
                }
                string info = $"minorFaction={fs.faction.loadID}\nminorIdeo={fi.id}\n";
                GameDataSaveLoader.SaveGame("LW-faiths-raw");
                File.WriteAllText(Path.Combine(GenFilePaths.SavedGamesFolderPath, "LW-faiths-raw.info"), info);
                LivingWorldMod.PrepareForRemoval();
                GameDataSaveLoader.SaveGame("LW-faiths");
                File.WriteAllText(Path.Combine(GenFilePaths.SavedGamesFolderPath, "LW-faiths.info"), info);
                // The prepared baseline: the same prepared world with the minor taken out again (the list, our record, the mark and the streak).
                string key = Faiths.KeyOf(fi);
                fs.faction.ideos.IdeosMinorListForReading.Remove(fi);
                fs.addedMinors.Remove(key);
                fs.colonyHeldMinors.Remove(key);
                fs.minorDropStreak.Remove(key);
                GameDataSaveLoader.SaveGame("LW-faiths-baseline");
                comp.preparedForRemoval = false;
                Log.Message(Tag + $"removal saves made: {fs.Name} holds {fi.name} as a minor faith we added (minors: {string.Join(", ", fs.faction.ideos.IdeosMinorListForReading.Select(m => m.name))})");
            }
            catch (Exception e)
            {
                bad.Add($"faiths removal: {e.GetType().Name}: {e.Message}");
            }
            return bad;
        }

        // ---- Round trip, ideo lists ----

        /// <summary>A short hash of the mixes, the announced majorities and every faction's faiths (primary and minors): equal before the save and after the reload.</summary>
        internal static string StateHash()
        {
            ulong total = 0;
            foreach (Settlement st in Find.WorldObjects.Settlements)
            {
                CompSettlementLife s = st.GetComponent<CompSettlementLife>();
                if (s == null || s.faithKeys == null) continue;
                var sb = new StringBuilder().Append(st.ID).Append('|').Append(s.faithMajority).Append('|');
                for (int i = 0; i < s.faithKeys.Count && i < s.faithShares.Count; i++) sb.Append(s.faithKeys[i]).Append('=').Append(s.faithShares[i].ToString("F4", System.Globalization.CultureInfo.InvariantCulture)).Append(';');
                total += Fnv(sb.ToString());
            }
            foreach (Faction f in Find.FactionManager.AllFactionsListForReading)
            {
                if (f.ideos == null) continue;
                var sb = new StringBuilder().Append("F").Append(f.loadID).Append('|').Append(f.ideos.PrimaryIdeo?.id ?? -1).Append('|');
                foreach (Ideo m in f.ideos.IdeosMinorListForReading) sb.Append(m?.id ?? -1).Append(',');
                // What we added (D2): nothing is written for a faction that has none, so the hash of a game without minors is what it was.
                if (LivingWorldComponent.Instance?.ExistingStateFor(f) is FactionState state && (state.addedMinors.Count > 0 || state.minorDropStreak.Count > 0 || state.colonyHeldMinors.Count > 0))
                {
                    sb.Append('+').Append(string.Join(",", state.addedMinors)).Append('~').Append(string.Join(",", state.minorDropStreak));
                    if (state.colonyHeldMinors.Count > 0) sb.Append('^').Append(string.Join(",", state.colonyHeldMinors));
                }
                total += Fnv(sb.ToString());
            }
            return total.ToString("x");
        }

        private static int AddedMinorFactions() => LivingWorldComponent.Instance?.factionStates.Count(fs => fs.addedMinors.Count > 0 || fs.minorDropStreak.Count > 0 || fs.colonyHeldMinors.Count > 0) ?? 0;

        private static ulong Fnv(string text)
        {
            ulong h = 14695981039346656037UL;
            foreach (char ch in text) h = (h ^ ch) * 1099511628211UL;
            return h;
        }

        /// <summary>No faction holds a faith twice, none holds one that is not registered, and every pawn's faith is registered (what a save must have to load without us).</summary>
        private static void IdeoLists(List<string> bad)
        {
            const string g = "ideos";
            int unregistered = 0, pawns = 0;
            foreach (Pawn p in Find.WorldPawns.AllPawnsAlive.Concat(Find.Maps.SelectMany(m => m.mapPawns.AllPawnsSpawned)))
            {
                if (p.ideo == null || p.Ideo == null) continue;
                pawns++;
                if (!Find.IdeoManager.IdeosListForReading.Contains(p.Ideo)) unregistered++;
            }
            Expect(bad, g, unregistered == 0, $"{unregistered} of {pawns} pawns follow a faith the ideo manager does not know");
            foreach (Faction f in Find.FactionManager.AllFactionsListForReading)
            {
                if (f.ideos == null) continue;
                List<Ideo> all = f.ideos.AllIdeos.ToList();
                Expect(bad, g, all.Distinct().Count() == all.Count, $"{f.Name} holds a faith twice");
                Expect(bad, g, all.All(i => i != null && Find.IdeoManager.IdeosListForReading.Contains(i)), $"{f.Name} holds a faith the ideo manager does not know");
            }
        }
    }
}
