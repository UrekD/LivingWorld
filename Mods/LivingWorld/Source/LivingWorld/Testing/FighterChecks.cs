using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing;

/// <summary>Plan fighter-gear with or without DLC and with Combat Extended. Real equipment, capacity changes and the actual battle draw.</summary>
internal static class FighterChecks
{
    internal static void Register()
    {
        var problems = new List<string>();
        AutoTest.Checks.Add(() => problems);
        AutoTest.OnBegin.Add(() =>
        {
            Rand.PushState(517354);
            try { Examples(problems); }
            finally { Rand.PopState(); }
        });
        if (CeCompat.Expected) return;
        int named = -1, alternate = -1, current = -1, legacy = -1;
        AutoTest.BeforeSave.Add(() =>
        {
            using var random = Rand.Block(517355);
            var map = Neighbourhood.Home;
            for (int i = 0; i < 12; i++)
            {
                var pawn = NewFighter();
                pawn.Name = new NameSingle("Fighter" + i);
                GenSpawn.Spawn(pawn, CellFinder.RandomClosewalkCellNear(map.Center, map, 12), map);
                pawn.health.Reset();
                if (i % 2 == 0) Equip(pawn, "Gun_BoltActionRifle", "Apparel_FlakVest");
            }
            var town = LivingWorldComponent.Instance.activeSettlements.Where(t => t.Active).Select(t => t.Settlement)
                .First(t => !t.Faction.HostileTo(Faction.OfPlayer) && Commissions.IssuerTown(t.ID, t.Faction) == t);
            Pawn best = Mercenaries.BestFighter(map);
            int Offer()
            {
                // Only fields already present in a pending letter before fighter choice.
                var l = (ChoiceLetter_VisitorPlea)LetterMaker.MakeLetter(LWLetterDefOf.LW_VisitorPlea);
                l.Label = l.Text = "Hire a fighter";
                l.kind = PleaKind.Mercenary;
                l.map = map;
                l.faction = l.relatedFaction = town.Faction;
                l.homeId = town.ID;
                l.silver = 390;
                l.asker = best;
                l.lookTargets = new LookTargets(best);
                l.StartTimeout(GenDate.TicksPerDay);
                Find.LetterStack.ReceiveLetter(l);
                return l.ID;
            }
            named = Offer();
            alternate = Offer();

            // Two equally strong passengers already on the road. Build one with only the old party fields.
            Pawn Veteran()
            {
                var pawn = NewFighter();
                GenSpawn.Spawn(pawn, CellFinder.RandomClosewalkCellNear(map.Center, map, 12), map);
                Prepare(pawn, true);
                return pawn;
            }
            // Change the passenger's condition after hire to distinguish arrival odds from a departure snapshot.
            var hired = Veteran();
            hired.needs.food.CurLevelPercentage = 0f;
            current = Mercenaries.Hire(hired, town.Faction, town, 390)?.ID
                ?? throw new InvalidOperationException("new fighter did not board");
            hired.needs.food.CurLevelPercentage = 0.8f;
            var old = WorldParty.Launch(LWPartyDefOf.LW_Envoy, Faction.OfPlayer, (Settlement)map.Parent, town);
            old.targetFactionId = town.Faction.loadID;
            old.mission = (byte)EnvoyMission.PlayerMercenary;
            old.pay = 390;
            old.strength = 30f;
            if (!old.Board(Veteran())) throw new InvalidOperationException("legacy fighter did not board");
            legacy = old.ID;
        });
        AutoTest.AfterReload.Add(() =>
        {
            ChoiceLetter_VisitorPlea Letter(int id) => Find.LetterStack.LettersListForReading
                .OfType<ChoiceLetter_VisitorPlea>().Single(l => l.ID == id);
            // Headless runs have no screen. Give the game's menu a real column and scroll budget.
            var screen = (UI.screenWidth, UI.screenHeight);
            try
            {
                (UI.screenWidth, UI.screenHeight) = (1280, 720);
                Choice(Letter(alternate), Letter(named), problems);
            }
            finally { (UI.screenWidth, UI.screenHeight) = screen; }
            Battle(WorldParty.All.Single(p => p.ID == legacy), 0, 85, 40f, problems);
            Battle(WorldParty.All.Single(p => p.ID == current), 2, 85, 60f, problems);
        });
    }

    private static Pawn NewFighter() => PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer,
        forceGenerateNewPawn: true, canGeneratePawnRelations: false, mustBeCapableOfViolence: true,
        fixedBiologicalAge: 30, forceBaselinerChance: 1f, forceNoGear: true));

    private static void Prepare(Pawn pawn, bool veteran)
    {
        foreach (var t in pawn.story.traits.allTraits.ToList()) pawn.story.traits.RemoveTrait(t);
        pawn.health.Reset();
        pawn.needs.food.CurLevelPercentage = pawn.needs.rest.CurLevelPercentage = pawn.needs.mood.CurLevelPercentage = 0.8f;
        pawn.skills.GetSkill(SkillDefOf.Shooting).Level = pawn.skills.GetSkill(SkillDefOf.Melee).Level = veteran ? 20 : 0;
        if (veteran) Equip(pawn, "Gun_ChargeRifle", "Apparel_PowerArmor", "Apparel_PowerArmorHelmet");
        else Equip(pawn, null);
    }

    private static void Battle(WorldParty party, int outcome, int unhurt, float help, List<string> problems)
    {
        var town = ((Settlement)party.Destination).GetComponent<CompSettlementLife>();
        var faction = town.Settlement.Faction;
        int goodwill = Math.Min(100, faction.BaseGoodwillWith(Faction.OfPlayer) + faction.CalculateAdjustedGoodwillChange(Faction.OfPlayer, 8));
        float before = town.garrison;
        int chance = FighterRisk.For(party.Passengers.Single()).Unhurt;
        int previous = Mercenaries.TestOutcome;
        Mercenaries.TestOutcome = outcome;
        try { PlayerDiplomacy.Answer(party); }
        finally { Mercenaries.TestOutcome = previous; }
        float gain = town.garrison - before;
        string report = $"fighter {chance}% unhurt, outcome {outcome}, garrison +{gain}, silver {party.silver}";
        Log.Message("[LivingWorld:test] " + report);
        if (chance != unhurt || Math.Abs(gain - help) > 0.01f)
            problems.Add($"{report}, expected {unhurt}% and +{help}");
        string letter = Find.LetterStack.LettersListForReading.OfType<ChoiceLetter>().LastOrDefault()?.Text.Resolve() ?? "";
        if (!letter.Contains($"garrison grew by {Mathf.RoundToInt(help)}.")) problems.Add($"{report}, the letter says '{letter}'");
        bool paid = outcome switch
        {
            2 => party.silver == 195,
            1 => party.silver == 390,
            _ => party.silver is >= 490 and <= 790
        };
        if (faction.BaseGoodwillWith(Faction.OfPlayer) != goodwill || party.pay != 390 || !paid)
            problems.Add($"{report}, contract {party.pay}, goodwill {faction.BaseGoodwillWith(Faction.OfPlayer)} expected {goodwill}");
        party.RecoverPassengers(Neighbourhood.Home);
    }

    private static void Choice(ChoiceLetter_VisitorPlea l, ChoiceLetter_VisitorPlea named, List<string> problems)
    {
        void Check(bool ok, string why)
        {
            if (!ok) problems.Add("fighter choice: " + why);
        }
        var map = l.map;
        Pawn original = l.asker;
        var other = map.mapPawns.FreeAdultColonistsSpawned.First(p => p != original && p.LabelShort.StartsWith("Fighter")
            && p.equipment.Primary == null && Mercenaries.CanGo(p));
        Prepare(original, true);
        Prepare(other, false);
        Check(l.OfferText.Resolve().Contains("\nHelps the town: Greatly"), "missing named fighter's help");
        var life = Commissions.IssuerTown(l.homeId, l.faction).GetComponent<CompSettlementLife>();
        float garrison = life.garrison;
        int contracts = Mercenaries.StatContracts;
        original.drafter.Drafted = true;
        l.OpenLetter();
        var dialog = Find.WindowStack.WindowOfType<Dialog_NodeTreeWithFactionInfo>();
        var node = (DiaNode)AccessTools.Field(typeof(Dialog_NodeTree), "curNode").GetValue(dialog);
        Check(node.options.Count == 4 && !node.options[1].resolveTree && Find.WindowStack.FloatMenu == null, "unexpected menu on open");
        string drafted = "LW_Travel_Drafted".Translate(original.LabelShort).Resolve();
        Check(node.options[0].disabled && node.options[0].disabledReason == drafted && !node.options[1].disabled,
            "drafted fighter must have a grey Send button with the reason and allow a substitute");
        node.options[1].action();
        var menu = Find.WindowStack.FloatMenu;
        var rows = (List<FloatMenuOption>)AccessTools.Field(typeof(FloatMenu), "options").GetValue(menu);
        var size = menu.InitialSize;
        Find.WindowStack.TryRemove(menu, doCloseSound: false);
        Check(dialog.IsOpen && !l.ArchivedOnly, "cancelling the menu lost the letter");
        Check(size.x > 0 && size.y > 0 && size.x <= UI.screenWidth && size.y <= UI.screenHeight, $"menu size {size}");
        var ready = map.mapPawns.FreeAdultColonistsSpawned.Where(Mercenaries.CanGo).ToList();
        Check(rows.Count >= 12 && rows.Count == map.mapPawns.FreeColonists.Count && rows.Count(r => !r.Disabled) == ready.Count, "roster coverage");
        Check(rows.Any(r => r.Disabled && r.Label.Contains(drafted)), "draft reason");
        string Line(Pawn p) => "LW_Fighter_Equipment".Translate(p.LabelShort, p.equipment.Primary?.LabelNoCount ?? "unarmed").Resolve()
            + "\n" + FighterRisk.For(p).ContractOutlook.Resolve();
        var labels = rows.Take(ready.Count).Select(r => r.Label).ToList();
        Check(ready.Select(Line).OrderBy(s => s).SequenceEqual(labels.OrderBy(s => s)), "wrong name, gear, chances or help");
        Check(ready.OrderByDescending(p => FighterRisk.For(p).Unhurt).Select(p => FighterRisk.For(p).Chances.Resolve())
            .SequenceEqual(labels.Select(s => s.Split('\n').ElementAtOrDefault(1))), "order");
        var pick = rows.Single(r => r.Label == Line(other));
        Check(pick.Label.EndsWith("\nHelps the town: Little"), "missing alternate's help");
        Check(labels.All(s => s.Split('\n').Length == 3)
            && rows.Skip(ready.Count).All(r => !r.Label.Contains("Helps the town")), "help on wrong rows");
        other.drafter.Drafted = true;
        pick.action();
        Check(!l.ArchivedOnly && other.Spawned && dialog.IsOpen && Mercenaries.StatContracts == contracts, "stale choice");
        other.drafter.Drafted = false;
        original.drafter.Drafted = false;
        int timeout = l.disappearAtTick;
        l.StartTimeout(0);
        pick.action();
        Check(other.Spawned && Mercenaries.StatContracts == contracts, "expired choice");
        l.disappearAtTick = timeout;
        pick.action();
        var send = named.Choices.First();
        Check(!send.disabled, "Send still grey after undrafting the named fighter");
        send.action();
        Check(l.ArchivedOnly && named.ArchivedOnly && !dialog.IsOpen && l.asker == original, "letter state");
        Check(life.garrison == garrison, "garrison changed before battle");
        foreach (var pawn in new[] { other, original })
        {
            var party = WorldParty.All.Single(p => p.Passengers.Contains(pawn));
            Check(party.Passengers.Count() == 1 && party.pay == 390 && party.Destination.ID == l.homeId
                && party.targetFactionId == l.faction.loadID && party.mission == (byte)EnvoyMission.PlayerMercenary, "contract terms");
            if (pawn == other) Battle(party, 1, 40, 20f, problems);
            else Battle(party, 0, 85, 60f, problems);
        }
        pick.action();
        Check(Mercenaries.StatContracts == contracts + 2 && original.Spawned && other.Spawned, "duplicate send");
        Log.Message($"[LivingWorld:test] fighter choice after reload: {rows.Count} rows, {ready.Count} ready, {size}, named {original.LabelShort}, alternate {other.LabelShort}, contracts {Mercenaries.StatContracts - contracts}");
    }

    private static ThingWithComps Gear(string name)
    {
        var def = ThingDef.Named(name);
        var item = (ThingWithComps)ThingMaker.MakeThing(def, def.MadeFromStuff ? ThingDefOf.Steel : null);
        item.TryGetComp<CompQuality>()?.SetQuality(QualityCategory.Normal, ArtGenerationContext.Colony);
        return item;
    }

    internal static void Equip(Pawn pawn, string weapon, params string[] apparel)
    {
        pawn.equipment.DestroyAllEquipment();
        pawn.apparel.DestroyAll();
        if (weapon != null) pawn.equipment.AddEquipment(Gear(weapon));
        foreach (string item in apparel) pawn.apparel.Wear((Apparel)Gear(item));
    }

    private sealed class ThrowingPart : StatPart
    {
        public override void TransformValue(StatRequest req, ref float val) => throw new InvalidOperationException("fighter test stat");
        public override string ExplanationPart(StatRequest req) => null;
    }

    private static void Examples(List<string> problems)
    {
        const string rifle = "Gun_BoltActionRifle", vest = "Apparel_FlakVest";
        Pawn p = NewFighter();
        try
        {
            foreach (var t in p.story.traits.allTraits.ToList()) p.story.traits.RemoveTrait(t);
            var map = Neighbourhood.Home;
            GenSpawn.Spawn(p, CellFinder.RandomClosewalkCellNear(map.Center, map, 12), map);
            BodyPartRecord Part(BodyPartDef def) => p.RaceProps.body.AllParts.First(b => b.def == def);
            void Reset(int level)
            {
                p.health.Reset();
                p.needs.food.CurLevelPercentage = p.needs.rest.CurLevelPercentage = p.needs.mood.CurLevelPercentage = 0.8f;
                p.skills.GetSkill(SkillDefOf.Shooting).Level = p.skills.GetSkill(SkillDefOf.Melee).Level = level;
            }

            void Check(bool ok, string why)
            {
                if (!ok) problems.Add("fighter: " + why);
            }

            string Forecast() => FighterRisk.Forecast(p, false).Resolve();
            if (CeCompat.Expected)
            {
                // CE replaces the accuracy scale, projectiles and armour units. Check each independently.
                Reset(8);
                Equip(p, rifle);
                int bare = FighterRisk.For(p).Unhurt;
                Equip(p, rifle, vest);
                var flak = FighterRisk.For(p);
                Check(!Forecast().Contains("ordinary odds") && !Forecast().Contains("recover"), "CE forecast");
                Equip(p, rifle, "Apparel_PowerArmor");
                int marine = FighterRisk.For(p).Unhurt;
                Check(bare > 50 && bare < flak.Unhurt && flak.Unhurt < marine, "CE rifle and armour");
                Reset(16);
                Check(FighterRisk.For(p).Unhurt > marine, "CE shooting skill");
                Log.Message($"[LivingWorld:test] CE Shooting 8 rifle unhurt {bare}, steel vest {flak.Chances}, marine {marine}, Shooting 16 marine {FighterRisk.For(p).Unhurt}");
                return;
            }

            Reset(0);
            Equip(p, null);
            var worst = FighterRisk.For(p);
            Check(worst.Unhurt == 40 && worst.Dead == 20 && worst.GarrisonHelp == 20f, $"minimum {worst.Chances} +{worst.GarrisonHelp}");
            Reset(8);
            // A small change in hunger leaves all three rounded odds alone. Help must still change.
            var fed = FighterRisk.For(p);
            p.needs.food.CurLevelPercentage = 0.343f;
            var hungry = FighterRisk.For(p);
            Check(fed.Unhurt == hungry.Unhurt && fed.Dead == hungry.Dead
                && Math.Abs(fed.GarrisonHelp - hungry.GarrisonHelp - 0.2f * 20f / 30f) < 0.001f,
                $"unrounded help {fed.GarrisonHelp} vs {hungry.GarrisonHelp}");
            Reset(8);
            Equip(p, rifle, vest);
            var normal = FighterRisk.For(p);
            Check(normal.Unhurt == 70 && normal.Dead == 5 && Math.Abs(normal.GarrisonHelp - 40f) < 0.7f,
                $"ordinary {normal.Chances} +{normal.GarrisonHelp}");
            Check(normal.Defeat.Unhurt == 55 && normal.Defeat.Dead == 12, $"ordinary, the defence lost: {normal.Defeat.Chances}");
            Check(Forecast().Contains("\nHelps the town: Well") && !FighterRisk.Forecast(p, true).Resolve().Contains("Helps the town"),
                "ordinary contract or home defence forecast");
            Check(Mercenaries.CanGo(p), "healthy fighter refused");
            p.skills.GetSkill(SkillDefOf.Melee).Level = 20;
            Check(FighterRisk.For(p).Unhurt == normal.Unhurt, "melee skill raised rifle odds");
            Check(FighterRisk.Forecast(p, false).Resolve().Contains("70% unhurt, 25% wounded, 5% killed."), "ordinary forecast");
            p.apparel.DestroyAll();
            Check(FighterRisk.For(p).Unhurt < normal.Unhurt && FighterRisk.Forecast(p, false).Resolve().Contains("Better armour"), "removed vest");
            p.equipment.DestroyAllEquipment();
            Check(FighterRisk.Forecast(p, false).Resolve().Contains("A weapon would help"), "unarmed advice");

            Reset(20);
            Equip(p, "Gun_ChargeRifle", "Apparel_PowerArmor", "Apparel_PowerArmorHelmet");
            var best = FighterRisk.For(p);
            Check(best.Unhurt == 85 && best.Dead == 1 && best.GarrisonHelp == 60f, $"maximum {best.Chances} +{best.GarrisonHelp}");

            foreach (int level in new[] { 3, 12 })
            {
                int Example(string name, (int safe, int dead) low, (int safe, int dead) high, string weapon = rifle, string body = vest, string helmet = null, Action change = null, bool bed = false)
                {
                    Reset(level);
                    Equip(p, weapon, body == null ? [] : helmet == null ? [body] : [body, helmet]);
                    change?.Invoke();
                    var risk = FighterRisk.For(p);
                    var defeat = risk.Defeat;
                    Check((risk.Unhurt, risk.Dead) == (level == 3 ? low : high), $"{name} {level} changed to {risk.Chances}");
                    // The displayed unhurt chance rounds the score, within half a point on either slope.
                    float expectedHelp = risk.Unhurt <= 70 ? 20f + (risk.Unhurt - 40) * 20f / 30f : 40f + (risk.Unhurt - 70) * 20f / 15f;
                    Check(Math.Abs(risk.GarrisonHelp - expectedHelp) < 0.7f, $"{name} {level} help +{risk.GarrisonHelp}");
                    Check(defeat.Unhurt <= risk.Unhurt && defeat.Dead >= risk.Dead && defeat.Dead <= 20, name + " defeat");
                    Check(Mercenaries.CanGo(p) != bed && Abroad.CanSend(p, true) != bed, name + " eligibility");
                    int[] counts = new int[3];
                    const int rolls = 2000;
                    for (int i = 0; i < rolls; i++) counts[risk.Roll()]++;
                    int[] expected = [risk.Unhurt, risk.Wounded, risk.Dead];
                    for (int i = 0; i < 3; i++)
                    {
                        float rate = expected[i] / 100f;
                        Check(Math.Abs(counts[i] - rolls * rate) <= 5f * Mathf.Sqrt(rolls * rate * (1f - rate)),
                            $"{name} {level} outcome {i}: {counts[i]} of {rolls}, expected {expected[i]}%");
                    }
                    Log.Message($"[LivingWorld:test] fighter {level} {name} {string.Join("/", expected)} counts {string.Join("/", counts)} lost {defeat.Unhurt}/{defeat.Wounded}/{defeat.Dead}");
                    return risk.Unhurt;
                }

                int naked = Example("naked", (44, 18), (53, 14), null, null);
                int bow = Example("bow", (51, 15), (57, 11), "Bow_Short", null);
                int ordinary = Example("rifle", (66, 7), (73, 4));
                int flak = Example("assault", (72, 4), (78, 3), "Gun_AssaultRifle");
                int marine = Example("marine", (78, 3), (85, 1), "Gun_ChargeRifle", "Apparel_PowerArmor", "Apparel_PowerArmorHelmet");
                int sword = Example("sword", (74, 4), (83, 1), "MeleeWeapon_LongSword", "Apparel_PlateArmor");
                Check(naked < bow && bow < ordinary && ordinary < flak && flak < marine && sword > bow, "gear order " + level);
                Check(Example("wound", (64, 8), (70, 5), change: () =>
                {
                    var cut = HediffMaker.MakeHediff(HediffDefOf.Cut, p, Part(BodyPartDefOf.Arm));
                    cut.Severity = 10f;
                    p.health.AddHediff(cut);
                }, bed: true) < ordinary, "wound");
                Check(Example("flu", (63, 8), (70, 5), change: () => p.health.AddHediff(HediffDef.Named("Flu")).Severity = 0.7f, bed: true) < ordinary, "flu");
                Check(Example("bionics", (68, 6), (74, 4), change: () =>
                {
                    p.health.AddHediff(HediffDef.Named("BionicArm"), Part(BodyPartDefOf.Arm));
                    p.health.AddHediff(HediffDef.Named("BionicEye"), Part(BodyPartDefOf.Eye));
                }) > ordinary, "bionics");
                Check(Example("starving", (56, 12), (63, 8), change: () => p.needs.food.CurLevelPercentage = 0f) < ordinary, "hunger");
                Check(Example("tired", (59, 10), (66, 7), change: () => p.needs.rest.CurLevelPercentage = 0.1f) < ordinary, "rest");
                Check(Example("mood", (62, 9), (69, 6), change: () => p.needs.mood.CurLevelPercentage = 0.1f) < ordinary, "mood");
            }

            Equip(p, rifle);
            foreach (string part in new[] { "Leg", "Hand", "Foot", "Arm", "Eye" })
            {
                Reset(13);
                p.health.AddHediff(HediffDefOf.MissingBodyPart, Part(DefDatabase<BodyPartDef>.GetNamed(part)));
                var risk = FighterRisk.For(p);
                Check(Forecast().Contains($"A new {part.ToLowerInvariant()} would help most."), $"missing {part} advice");
                if (part != "Leg") continue;
                Log.Message($"[LivingWorld:test] Shooting 13 rifle missing leg {Forecast()}");
                // The unmodified movement rule costs 10 points at 50% Moving.
                Check((risk.Unhurt, risk.Wounded, risk.Dead) == (53, 34, 13), $"missing leg {risk.Chances}");
            }
            Reset(20);
            Equip(p, "Gun_ChargeRifle", "Apparel_PowerArmor", "Apparel_PowerArmorHelmet");
            p.health.AddHediff(HediffDef.Named("PegLeg"), Part(BodyPartDefOf.Leg));
            Check(!Forecast().Contains("A new") && !Forecast().Contains("recover"), "peg leg advice");
            foreach (string name in new[] { "BadBack", "Frail" })
            {
                Reset(20);
                p.health.AddHediff(HediffDef.Named(name), Part(BodyPartDefOf.Torso));
                Check(!Forecast().Contains("recover"), name + " advice");
            }
            Reset(20);
            var scar = HediffMaker.MakeHediff(HediffDefOf.Cut, p, Part(BodyPartDefOf.Leg));
            scar.Severity = 10f;
            scar.TryGetComp<HediffComp_GetsPermanent>().IsPermanent = true;
            p.health.AddHediff(scar);
            Check(!Forecast().Contains("recover"), "scar advice");
            Reset(20);
            p.health.AddHediff(HediffDefOf.BloodLoss).Severity = 0.4f;
            Check(Forecast().Contains("recover"), "blood loss advice");
            // Major flu still leaves a level 20 shooter at the cap in this gear.
            Reset(14);
            p.health.AddHediff(HediffDef.Named("Flu")).Severity = 0.7f;
            Check(Forecast().Contains("recover"), "flu advice " + Forecast());
            Check(!Mercenaries.CanGo(p) && Mercenaries.TravelBlocker(p, true) is "LW_Travel_Rest" or "LW_Travel_Health", "flu refusal");

            Reset(20);
            p.health.AddHediff(HediffDef.Named("SmokeleafHigh"));
            Check(Forecast().Contains("recover"), "smokeleaf advice");
            Reset(20);
            p.needs.food.CurLevelPercentage = 0f;
            Check(Forecast().Contains("A meal"), "food advice");
            Reset(20);
            p.needs.rest.CurLevelPercentage = 0f;
            Check(Forecast().Contains("Sleep"), "sleep advice");
            Reset(20);
            p.needs.mood.CurLevelPercentage = 0f;
            Check(Forecast().Contains("Better spirits"), "mood advice");

            Reset(8);
            Equip(p, null);
            int hands = FighterRisk.For(p).Unhurt;
            foreach (string weapon in new[] { "Weapon_GrenadeEMP", "Gun_EmpLauncher", "Gun_TripleRocket" })
            {
                Equip(p, weapon);
                Check(FighterRisk.For(p).Unhurt == hands, weapon + " sustained fire");
            }
            // A held item without any attack counts as bare hands, and a score that is no number as an ordinary fighter.
            var blunted = ThingDef.Named("MeleeWeapon_LongSword");
            var attacks = blunted.tools;
            float ordinaryArmour = Tuning.T.fighterArmour;
            try
            {
                blunted.tools = [];
                Equip(p, blunted.defName);
                var held = FighterRisk.For(p);
                Check(held.Unhurt == hands && held.GarrisonHelp is >= 20f and < 40f, $"item without attacks {held.Chances} +{held.GarrisonHelp}");
                Equip(p, null);
                Tuning.T.fighterArmour = 0f;
                Check(FighterRisk.For(p).GarrisonHelp == 40f, "score that is not a number");
            }
            finally
            {
                blunted.tools = attacks;
                Tuning.T.fighterArmour = ordinaryArmour;
            }
            Equip(p, rifle, "Apparel_ShieldBelt");
            p.skills.GetSkill(SkillDefOf.Shooting).Level = 20;
            Check(FighterRisk.For(p).Unhurt == hands && Forecast().Contains("shield"), "shield blocks rifle");
            Equip(p, null);
            p.health.AddHediff(HediffDef.Named("PowerClaw"), Part(BodyPartDefOf.Hand));
            Check(FighterRisk.For(p).Unhurt > hands && !Forecast().Contains("A weapon would help"), "power claw");

            Reset(3);
            Equip(p, rifle);
            var hit = StatDefOf.ShootingAccuracyPawn;
            var parts = hit.parts;
            var curve = hit.postProcessCurve;
            try
            {
                hit.parts = [new ThrowingPart()];
                hit.postProcessCurve = null;
                Check(FighterRisk.For(p).Unhurt == 54, "no accuracy curve should use training");
                hit.postProcessCurve = curve;
                var fallback = FighterRisk.For(p);
                Check(fallback.Unhurt == 70 && fallback.Dead == 5 && fallback.GarrisonHelp == 40f && fallback.Defeat.Unhurt == 55 && fallback.Defeat.Dead == 12
                    && Forecast().Contains("ordinary odds"), "stat fallback");
            }
            finally { hit.parts = parts; hit.postProcessCurve = curve; }

            // Check the effects of vanilla traits and conditions through the same finished stats as modded ones.
            int WithTrait(string name, int degree = 0)
            {
                var trait = new Trait(TraitDef.Named(name), degree);
                p.story.traits.GainTrait(trait);
                try { return FighterRisk.For(p).Unhurt; }
                finally { p.story.traits.RemoveTrait(trait); }
            }

            Reset(8);
            Equip(p, "MeleeWeapon_LongSword", vest);
            int melee = FighterRisk.For(p).Unhurt;
            p.skills.GetSkill(SkillDefOf.Shooting).Level = 20;
            Check(FighterRisk.For(p).Unhurt == melee && WithTrait("Nimble") > melee, "melee skill or dodge");
            Reset(3);
            Equip(p, rifle, vest);
            Check(WithTrait("ShootingAccuracy", -1) != FighterRisk.For(p).Unhurt, "trigger-happy");
            Reset(8);
            Check(WithTrait("Tough") > normal.Unhurt, "incoming damage");
            p.health.AddHediff(HediffDefOf.BloodLoss).Severity = 0.3f;
            Check(FighterRisk.For(p).Unhurt < normal.Unhurt, "blood loss");
            Reset(8);
            p.health.AddHediff(HediffDefOf.MissingBodyPart, Part(BodyPartDefOf.Eye));
            Check(FighterRisk.For(p).Unhurt < normal.Unhurt, "missing eye");
            Reset(8);
            p.health.AddHediff(HediffDef.Named("GoJuiceHigh"));
            Check(FighterRisk.For(p).Unhurt > normal.Unhurt, "go-juice");
            Reset(8);
            var addiction = (Hediff_Addiction)p.health.AddHediff(HediffDef.Named("PsychiteAddiction"));
            p.needs.AddOrRemoveNeedsAsAppropriate();
            addiction.Need.CurLevel = 0f;
            Check(FighterRisk.For(p).Unhurt < normal.Unhurt, "withdrawal");
        }
        finally
        {
            if (p.Spawned) p.DeSpawn();
            Find.WorldPawns.PassToWorld(p, PawnDiscardDecideMode.Discard);
        }
    }
}
