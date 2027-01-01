using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI.Group;

namespace LivingWorld.Testing
{
    /// <summary>Plan "homeward", the known people among the colony's former prisoners (People/FiguresOnceHeld.cs): how they are remembered, who comes
    /// back with visitors and who with a band, and the places of their own in the list.</summary>
    internal static partial class HomewardChecks
    {
        private static void OnceHeldCases()
        {
            Case("remembered as treated", Treated);
            Case("remembered as returned for peace", ReturnedForPeace);
            Case("a known merchant escapes", MerchantEscapes);
            Case("held again", HeldTwice);
            Case("paid for, then one of the colony's own", PaidThenJoined);
            Case("ransomed, back with visitors", BackAsVisitor);
            Case("escaped, back with a band", BackWithBand);
            Case("escaped, home town taken", BackFromRefuge);
            Case("places of their own", OwnPlaces);
        }

        /// <summary>The list entry of somebody who left the colony's cells, as the People page shows it; <paramref name="earlier"/>: the deeds they had before that day.</summary>
        private static Figure Remembered(Pawn p, FigureRole how, Settlement home, int silver, Treatment treated, ChronicleEventDef deed, int earlier = 0)
        {
            Figure f = Figures.Of(p);
            Expect(f != null && f.role == how && f.status == FigureStatus.Active && f.homeId == home.ID && f.homeName == home.Label && f.factionId == home.Faction.loadID,
                $"remembered as {f?.role.ToString() ?? "nobody"} ({f?.status}) of {f?.homeName}, expected {how} of {home.Label}");
            if (f == null) return null;
            Expect(Comp.figures.Count(x => x.pawn == p) == 1, "in the list more than once");
            Expect(f.tradedSilver == silver && f.Traded == 0f && f.treated == treated && f.friends.Count == 0 && f.visits == 1,
                $"silver {f.tradedSilver}, as trade {f.Traded}, treated {f.treated} (expected {treated}), {f.friends.Count} friends, {f.visits} visits");
            Expect(deed == null ? f.deeds.Count == earlier : f.deeds.Count == earlier + 1 && Comp.chronicle.Get(f.deeds[earlier])?.def == deed,
                $"{f.deeds.Count} deeds, the last {(f.deeds.Count > 0 ? Comp.chronicle.Get(f.deeds[f.deeds.Count - 1])?.def.defName : "none")}");
            string line = Figures.HeldLine(f), date = GenDate.DateFullStringAt(LegendsExport.SimToAbs(f.sinceTicks), Vector2.zero);
            Expect(line != null && line.Contains(date) && !line.Contains("{") && !line.Contains("LW_") && (silver == 0 || line.Contains(silver.ToString()))
                && (treated == Treatment.Unknown || line.Contains(("LW_People_Treated_" + treated).Translate().Resolve())), $"the page says '{line}'");
            return f;
        }

        private static void Like(Pawn p, Pawn colonist)
        {
            var memory = (Thought_MemorySocial)ThoughtMaker.MakeThought(ThoughtDefOf.RescuedMe);
            memory.opinionOffset = 100f;
            p.needs.mood.thoughts.memories.TryGainMemory(memory, colonist);
        }

        private static void Hurt(Pawn p, Pawn by)
        {
            p.needs.mood.thoughts.memories.TryGainMemory(ThoughtDefOf.HarmedMe, by);
            if (!p.needs.mood.thoughts.memories.Memories.Any(m => m.def == ThoughtDefOf.HarmedMe && m.otherPawn == by)) throw new InvalidOperationException("the blow left no memory");
        }

        private static void Treated()
        {
            (Faction f, Settlement town) = People(hostile: true);
            Pawn colonist = Home.mapPawns.FreeColonistsSpawned.First(), other = Captive(f);
            void Escape(Action<Pawn> treat, Treatment expected)
            {
                Pawn p = Captive(f);
                treat(p);
                WalkOff(p);
                Remembered(p, FigureRole.Escaped, town, 0, expected, null);
            }
            Escape(p => Like(p, colonist), Treatment.Well);
            Escape(p => { Like(p, colonist); Hurt(p, colonist); }, Treatment.Badly);
            Escape(p => p.health.AddHediff(HediffDefOf.Malnutrition).Severity = 0.5f, Treatment.Badly);
            Escape(p => Hurt(p, other), Treatment.Unknown); // no colonist's blow
        }

        private static void ReturnedForPeace()
        {
            (Faction f, Settlement town) = People(hostile: true);
            bool hostages = LivingWorldMod.Stored.hostages;
            try
            {
                LivingWorldMod.Stored.hostages = true;
                WardChecks.Relate(f, FactionRelationKind.Hostile, -80);
                if (!Hostages.PeaceOpen(f, out string reason)) throw new InvalidOperationException($"no peace with {f.Name}: {reason}");
                Pawn p = Captive(f);
                PrisonerRecord r = Prisoners.RecordOf(p);
                r.lw_kind = HostageKind.Ruler;
                Expect(Hostages.CountingFor(f) == r, "precondition: the hostage does not count for their people");
                Hostages.AcceptPeace(p, r.capturedTick);
                Expect(!f.HostileTo(Faction.OfPlayer), "no peace for the hostage");
                Walk(p);
                Remembered(p, FigureRole.Returned, town, 0, Treatment.Unknown, LWChronicleDefOf.LW_HostagePeace);
            }
            finally
            {
                LivingWorldMod.Stored.hostages = hostages;
                WardChecks.Clear(); // the relations as they were
            }
        }

        private static void MerchantEscapes()
        {
            (Faction f, Settlement town) = People(hostile: true);
            Pawn p = Captive(f, known: town);
            WalkOff(p);
            Expect(Figures.Of(p) is { role: FigureRole.Merchant, treated: Treatment.Unknown } known && Figures.HeldLine(known) == null, $"a merchant became {Figures.Of(p)?.role.ToString() ?? "nobody"}");
        }

        /// <summary>One entry for one person: escaped, then ransomed, then set free.</summary>
        private static void HeldTwice()
        {
            (Faction f, Settlement town) = People(hostile: true);
            Comp.StateFor(f).treasury = Math.Max(Comp.StateFor(f).treasury, 5000f);
            Pawn p = Captive(f);
            WalkOff(p);
            Figure known = Remembered(p, FigureRole.Escaped, town, 0, Treatment.Unknown, null);
            Recapture(p);
            Expect(known.status == FigureStatus.Captured, $"{known.status} in the colony's cells");
            // Known to the colony, but no merchant or warlord: their people pay for the person they are.
            int asked = Prisoners.RansomFor(Comp, Prisoners.RecordOf(p), f), plain = Mathf.RoundToInt(p.MarketValue * 0.06f) * 10;
            Expect(f.leader == p || Mathf.Abs(asked - Mathf.Min(plain, 1500)) <= 10, $"caught again their people offer {asked} silver, for a stranger of the same worth {plain}");
            Dearer(p, f, known);
            OfferResult result = Prisoners.TryAcceptRansom(p, 100, Prisoners.RecordOf(p).capturedTick);
            Expect(result == OfferResult.Done, $"the ransom was {result}");
            ToEdge(p);
            Walk(p);
            Expect(Remembered(p, FigureRole.Ransomed, town, 100, Treatment.Unknown, LWChronicleDefOf.LW_PrisonerRansomed, earlier: 1) == known, "another entry for the same person");
            Recapture(p);
            Like(p, Home.mapPawns.FreeColonistsSpawned.First());
            ReleaseAndWalkOff(p);
            Walk(p);
            Expect(Figures.Of(p) == known && known is { role: FigureRole.Freed, Available: true, tradedSilver: 0f } && known.friends.Count > 0 && Figures.HeldLine(known) == null,
                $"set free, but remembered as {Figures.Of(p)?.role.ToString() ?? "nobody"} with {known.tradedSilver} silver and {known.friends.Count} friends");
        }

        /// <summary>Whichever way they left the colony's cells the time before, they cost what a stranger of their worth does; a merchant and a warlord cost two and a half times that.</summary>
        private static void Dearer(Pawn p, Faction f, Figure known)
        {
            float were = Comp.StateFor(f).treasury;
            FigureRole role = known.role;
            try
            {
                Comp.StateFor(f).treasury = 20000f; // the purse sets no limit
                foreach (FigureRole how in new[] { FigureRole.Ransomed, FigureRole.Returned, FigureRole.Escaped, FigureRole.Merchant, FigureRole.Warlord })
                {
                    known.role = how;
                    float worth = p.MarketValue * 0.6f * (how is FigureRole.Merchant or FigureRole.Warlord ? 2.5f : 1f) * (f.leader == p ? 5f : 1f);
                    int asked = Prisoners.RansomFor(Comp, Prisoners.RecordOf(p), f), fair = Mathf.RoundToInt(Mathf.Min(worth, 5000f) / 10f) * 10;
                    Expect(asked == fair, $"as {how} their people offer {asked} silver, not {fair}");
                }
            }
            finally
            {
                known.role = role;
                Comp.StateFor(f).treasury = were;
            }
        }

        /// <summary>Their people paid, and on the way out the colony took them in instead: who leaves its map with a caravan is its own, not somebody gone.</summary>
        private static void PaidThenJoined()
        {
            (Faction f, Settlement town) = People(hostile: true);
            Comp.StateFor(f).treasury = Math.Max(Comp.StateFor(f).treasury, 5000f);
            Pawn p = Captive(f);
            WalkOff(p);
            Figure known = Remembered(p, FigureRole.Escaped, town, 0, Treatment.Unknown, null);
            Recapture(p);
            OfferResult result = Prisoners.TryAcceptRansom(p, 100, Prisoners.RecordOf(p).capturedTick);
            Expect(result == OfferResult.Done && Homeward.TripOf(p) is { Leaving: true }, $"the ransom was {result}, and they are not on their way out");
            p.guest.SetGuestStatus(null);
            p.SetFaction(Faction.OfPlayer);
            Expect(known.status == FigureStatus.Joined && Homeward.TripOf(p) is { Leaving: true }, $"taken in, they are {known.status}");
            // With a caravan: alone over the edge they would go home to their town.
            Caravan caravan = CaravanExitMapUtility.ExitMapAndCreateCaravan(new[] { p }, Faction.OfPlayer, Home.Tile, Home.Tile, PlanetTile.Invalid, sendMessage: false);
            try { Expect(caravan.ContainsPawn(p) && known.status == FigureStatus.Joined && Homeward.TripOf(p) == null, $"in a caravan of the colony its own is {known.status}"); }
            finally
            {
                if (!caravan.Destroyed)
                {
                    caravan.RemoveAllPawns();
                    caravan.Destroy();
                }
            }
        }

        private static void Recapture(Pawn p)
        {
            Find.WorldPawns.RemovePawn(p);
            p.health.RemoveAllHediffs();
            GenSpawn.Spawn(p, CellFinder.RandomClosewalkCellNear(Home.Center, Home, 10), Home);
            p.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Prisoner);
            if (Prisoners.RecordOf(p) == null) throw new InvalidOperationException("the second capture made no record");
        }

        /// <summary>A group of this town on the colony's map; visitors or raiders, all armed.</summary>
        private static (Lord lord, IncidentContext ctx) Group(Faction f, Settlement from, int count, ContextKind kind, PawnKindDef of)
        {
            var pawns = new List<Pawn>();
            for (int i = 0; i < count; i++)
            {
                Pawn p = TestPeople.New(of, f, 30f);
                if (p.equipment.Primary == null) p.equipment.AddEquipment((ThingWithComps)ThingMaker.MakeThing(ThingDef.Named("MeleeWeapon_Knife"), ThingDefOf.Steel));
                GenSpawn.Spawn(p, CellFinder.RandomClosewalkCellNear(Home.Center, Home, 10), Home);
                pawns.Add(p);
                mine.Add(p);
            }
            LordJob job = kind == ContextKind.Visit ? new LordJob_VisitColony(f, Home.Center) : new LordJob_DefendPoint(Home.Center);
            Lord lord = LordMaker.MakeNewLord(f, job, Home, pawns);
            return (lord, new IncidentContext { id = Comp.NextId(), kind = kind, originId = from.ID, originName = from.Label, factionId = f.loadID, partyId = from.ID, lordId = lord.loadID });
        }

        /// <summary>The group arrives in a world that knows only the people of this case.</summary>
        private static List<string> Arrive(Lord lord, IncidentContext ctx)
        {
            List<Figure> all = Comp.figures;
            Comp.figures = all.Where(x => mine.Contains(x.pawn)).ToList();
            Figures.ResetCache();
            Figures.TestForceOnceHeld = true;
            try { return Messages(() => Figures.Notify_GroupArrived(lord, ctx)); }
            finally
            {
                Figures.TestForceOnceHeld = false;
                Comp.figures = all;
                Figures.ResetCache();
            }
        }

        private static string Was(Figure f) => ("LW_OnceHeld_Was_" + f.role).Translate(Mathf.RoundToInt(f.tradedSilver).Named("SILVER")).Resolve();

        /// <summary>They come with their town's visitors and bring nothing; whoever was treated badly does not.</summary>
        private static void BackAsVisitor()
        {
            (Faction f, Settlement town) = People(hostile: false);
            try
            {
                Pawn p = Paid(f);
                ToEdge(p);
                Walk(p);
                Figure known = Remembered(p, FigureRole.Ransomed, town, 100, Treatment.Unknown, LWChronicleDefOf.LW_PrisonerRansomed);
                WardChecks.Relate(f, FactionRelationKind.Neutral, 0); // no ruler comes along at this goodwill
                known.treated = Treatment.Badly;
                (Lord lord, IncidentContext ctx) = Group(f, town, 3, ContextKind.Visit, p.kindDef);
                Arrive(lord, ctx);
                Expect(!p.Spawned && lord.ownedPawns.Count == 3, "whoever was treated badly came for a visit");
                (lord, ctx) = Group(f, town, 3, ContextKind.Visit, p.kindDef);
                known.treated = Treatment.Unknown; // only now: making the lord already runs the arrival hook, with the chance of the game
                (int silver, int gifts, int visits) = (Demands.ColonySilver(Home), Figures.StatFreedReturns, Figures.StatOnceHeldVisits);
                List<string> told = Arrive(lord, ctx);
                Expect(p.Spawned && p.GetLord() == lord && lord.ownedPawns.Count == 3 && Figures.StatOnceHeldVisits == visits + 1,
                    $"not among the {lord.ownedPawns.Count} visitors: spawned {p.Spawned}, in the group {p.GetLord() == lord}, {Figures.StatOnceHeldVisits - visits} visits counted");
                Expect(Demands.ColonySilver(Home) == silver && Figures.StatFreedReturns == gifts, "a gift from someone who owes the colony nothing");
                Expect(told.Count(t => t.Contains(Was(known))) == 1, "not recognised in one line: " + string.Join(" | ", told));
                Expect(known.visits == 2 && known.role == FigureRole.Ransomed && known.Alive, $"after the visit {known.role}, {known.visits} visits");
            }
            finally { WardChecks.Clear(); }
        }

        private static Pawn Fighter(Faction f)
        {
            for (int i = 0; i < 30; i++)
            {
                Pawn p = Captive(f, age: 30f, kind: f.def.basicMemberKind);
                if (!p.WorkTagIsDisabled(WorkTags.Violent) && !p.kindDef.canBeSapper && !p.kindDef.isGoodBreacher) return p;
            }
            throw new InvalidOperationException($"no fighter among the people of {f.Name}");
        }

        /// <summary>An unarmed escaped prisoner takes the place and the weapon of one ordinary raider; the band is as big and as well armed as before.
        /// A band of two stays as it is.</summary>
        private static void BackWithBand()
        {
            (Faction f, Settlement town) = People(hostile: true);
            try
            {
                WardChecks.Relate(f, FactionRelationKind.Hostile, -80);
                Pawn p = Fighter(f);
                p.equipment.DestroyAllEquipment();
                WalkOff(p);
                Figure known = Remembered(p, FigureRole.Escaped, town, 0, Treatment.Unknown, null);
                (Lord lord, IncidentContext ctx) = Group(f, town, 2, ContextKind.Raid, p.kindDef);
                Arrive(lord, ctx);
                Expect(!p.Spawned && lord.ownedPawns.Count == 2, "with a band too small for it");
                (lord, ctx) = Group(f, town, 4, ContextKind.Raid, p.kindDef);
                var before = new List<Pawn>(lord.ownedPawns);
                float power = before.Sum(x => x.kindDef.combatPower);
                int rides = Figures.StatOnceHeldRides;
                var weapons = new List<ThingWithComps>();
                foreach (Pawn fighter in before)
                {
                    fighter.equipment.DestroyAllEquipment();
                    var rifle = (ThingWithComps)ThingMaker.MakeThing(ThingDef.Named("Gun_BoltActionRifle"));
                    rifle.TryGetComp<CompBiocodable>().CodeFor(fighter);
                    fighter.equipment.AddEquipment(rifle);
                    weapons.Add(rifle);
                }
                Arrive(lord, ctx);
                Expect(!p.Spawned && Figures.StatOnceHeldRides == rides && lord.ownedPawns.SequenceEqual(before)
                    && before.Select(x => x.equipment.Primary).SequenceEqual(weapons), "an unarmed escapee replaced a fighter whose rifle was biocoded");
                if (p.Spawned) return;
                // With transferable rifles the same band must still accept the escapee.
                foreach (ThingWithComps weapon in weapons) weapon.TryGetComp<CompBiocodable>().UnCode();
                List<string> told = Arrive(lord, ctx);
                Expect(p.Spawned && p.GetLord() == lord && Figures.StatOnceHeldRides == rides + 1, "not with the band");
                Expect(lord.ownedPawns.Count == 4 && before.Count(x => x.Destroyed) == 1 && !before[0].Destroyed && Mathf.Abs(lord.ownedPawns.Sum(x => x.kindDef.combatPower) - power) < 0.1f,
                    $"the band has {lord.ownedPawns.Count} fighters of 4, {before.Count(x => x.Destroyed)} replaced");
                Expect(weapons.Contains(p.equipment.Primary), "the escapee did not take a rifle from the band");
                Expect(lord.ownedPawns.All(x => x.equipment?.Primary != null), $"{lord.ownedPawns.Count(x => x.equipment?.Primary == null)} of the band have no weapon");
                Expect(told.Count(t => t.Contains(Was(known))) == 1, "not recognised in one line: " + string.Join(" | ", told));
                Expect(known.visits == 2 && known.role == FigureRole.Escaped && known.Alive, $"after the raid {known.role}, {known.visits} visits");
            }
            finally { WardChecks.Clear(); }
        }

        /// <summary>Their town falls to another people: the entry stays as it was, and they come with a band of a town their people still hold.</summary>
        private static void BackFromRefuge()
        {
            (Faction f, Settlement home, Faction taker) = TwoTowns();
            try
            {
                WardChecks.Relate(f, FactionRelationKind.Hostile, -80);
                Pawn p = Fighter(f);
                WalkOff(p);
                Figure known = Remembered(p, FigureRole.Escaped, home, 0, Treatment.Unknown, null);
                (int id, string line) = (known.id, Figures.HeldLine(known));
                Settlement refuge = Kin.NearestOwnTown(home.Tile, Territory.LayerOf(home.Tile), home.ID, f, reachable: true);
                Hand(home, taker);
                (Lord lord, IncidentContext ctx) = Group(f, refuge, 4, ContextKind.Raid, p.kindDef);
                Arrive(lord, ctx);
                Expect(p.Spawned && p.GetLord() == lord, "not with the band of the town their people still hold");
                Expect(Figures.Of(p) == known && known.id == id && known.homeId == refuge.ID && known.homeName == refuge.Label && Figures.HeldLine(known) == line,
                    $"the entry did not survive the changed home: {known.homeName}, '{Figures.HeldLine(known)}'");
            }
            finally
            {
                Hand(home, f);
                WardChecks.Clear();
            }
        }

        /// <summary>A full list: former prisoners push out nobody but each other, and nobody pushes them out.</summary>
        private static void OwnPlaces()
        {
            (Faction f, Settlement town) = People(hostile: true);
            List<Figure> all = Comp.figures;
            try
            {
                Comp.figures = new List<Figure>();
                for (int i = 0; i < Figures.MaxFigures; i++)
                    Comp.figures.Add(new Figure { id = Comp.NextId(), role = FigureRole.Merchant, status = FigureStatus.Active, name = "filler", deeds = new List<int> { 1 } });
                Figures.ResetCache();
                int Others() => Comp.figures.Count(x => !x.OnceHeld);
                var held = new List<Figure>();
                for (int i = 0; i < Figures.MaxOnceHeld; i++)
                {
                    Pawn p = Captive(f);
                    WalkOff(p);
                    if (Figures.Of(p) is not { } known) throw new InvalidOperationException($"prisoner {i} is not remembered");
                    known.sinceTicks -= GenDate.TicksPerDay * (Figures.MaxOnceHeld - i);
                    held.Add(known);
                }
                held[0].visits = 4; // the oldest, but no stranger
                Expect(Comp.figures.Count(x => x.OnceHeld) == Figures.MaxOnceHeld && Others() == Figures.MaxFigures, $"{Comp.figures.Count(x => x.OnceHeld)} former prisoners and {Others()} others");
                WalkOff(Captive(f));
                Expect(Comp.figures.Count(x => x.OnceHeld) == Figures.MaxOnceHeld && Others() == Figures.MaxFigures, $"one more: {Comp.figures.Count(x => x.OnceHeld)} former prisoners and {Others()} others");
                Expect(Comp.figures.Contains(held[0]) && !Comp.figures.Contains(held[1]), "not the least met and oldest made room");
                held[5].status = FigureStatus.Dead;
                WalkOff(Captive(f));
                Expect(!Comp.figures.Contains(held[5]) && Comp.figures.Contains(held[2]), "the dead one did not make room first");
                Pawn merchant = Captive(f, known: town);
                Expect(Figures.Of(merchant) != null && Comp.figures.Count(x => x.OnceHeld) == Figures.MaxOnceHeld && Others() == Figures.MaxFigures,
                    $"a new merchant: {Comp.figures.Count(x => x.OnceHeld)} former prisoners and {Others()} others");
            }
            finally
            {
                Comp.figures = all;
                Figures.ResetCache();
            }
        }
    }
}
