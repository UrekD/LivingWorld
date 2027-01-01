using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;

namespace LivingWorld;

/// <summary>One assessment for both offers and both battles. Passengers do not tick in a WorldParty.
/// Read the pawn again at the battle, including for parties already travelling in an older save.</summary>
internal readonly struct FighterRisk
{
    internal readonly int Unhurt, Dead;
    internal int Wounded => 100 - Unhurt - Dead;
    private readonly string advice;
    private readonly float score;
    internal FighterRisk Defeat => new(score * Tuning.T.fighterLostFactor, advice);

    // Each of skill, weapon and protection contributes ten points for an ordinary fighter.
    private const float OrdinaryScore = 30f, BestScore = 45f;
    private static float Interpolate(float score, float low, float normal, float high) =>
        score <= OrdinaryScore ? Mathf.Lerp(low, normal, score / OrdinaryScore)
            : Mathf.Lerp(normal, high, (score - OrdinaryScore) / (BestScore - OrdinaryScore));

    // Only round the percentages, so letter and draw agree without losing fractional garrison help.
    private FighterRisk(float score, string advice)
    {
        var t = Tuning.T;
        int Chance(int low, int normal, int high) => Mathf.RoundToInt(Interpolate(score, low, normal, high));
        Dead = Mathf.Clamp(Chance(t.fighterWorstDead, t.fighterNormalDead, t.fighterBestDead), 1, 98);
        Unhurt = Mathf.Clamp(Chance(t.fighterWorstUnhurt, t.fighterNormalUnhurt, t.fighterBestUnhurt), 1, 99 - Dead);
        this.score = score;
        this.advice = advice;
    }

    internal float GarrisonHelp => Interpolate(score, Tuning.T.fighterWorstHelp, Tuning.T.fighterNormalHelp, Tuning.T.fighterBestHelp);

    internal int Roll()
    {
        if (Mercenaries.TestOutcome >= 0) return Mercenaries.TestOutcome;
        int draw = Rand.Range(0, 100);
        return draw < Unhurt ? 0 : draw < 100 - Dead ? 1 : 2;
    }

    // The pawn's finished hit stat already includes the relevant skill, eyes, hands and traits.
    // The same game's curve at the skill alone gives a reference for separating training from injury.
    private static float Accuracy(StatDef hit, float value, bool handling)
    {
        float At(float skill) => Reference(hit, skill, handling);
        float ordinary = At(8f);
        return value <= ordinary ? 10f * Mathf.InverseLerp(At(0f), ordinary, value)
            : 10f + 6f * Mathf.InverseLerp(ordinary, At(20f), value);
    }

    // CE's weapon handling curve takes a base plus a fifth of Shooting, not the skill level.
    private static float Reference(StatDef hit, float level, bool handling) =>
        hit.postProcessCurve?.Evaluate(handling ? 1f + 0.2f * level : level) ?? level;

    internal static FighterRisk For(Pawn p)
    {
        try { return Estimate(p); }
        catch (System.Exception e)
        {
            Log.WarningOnce($"[LivingWorld] Could not assess fighter, using ordinary odds. {e}", 0x4c574667);
            return new FighterRisk(OrdinaryScore, "LW_Fighter_Fallback");
        }
    }

    private static FighterRisk Estimate(Pawn p)
    {
        ThingWithComps weapon = p.equipment?.Primary;
        float damage = WeaponDamage(p, weapon, out bool ranged, out bool blocked);
        StatDef hit = ranged ? StatDefOf.ShootingAccuracyPawn : StatDefOf.MeleeHitChance;
        int level = p.skills?.GetSkill(ranged ? SkillDefOf.Shooting : SkillDefOf.Melee)?.Level ?? 0;
        bool handling = ranged && CeCompat.Expected;
        float trained = Accuracy(hit, Reference(hit, level, handling), handling);
        float aim = hit.postProcessCurve == null ? trained : Accuracy(hit, p.GetStatValue(hit), handling);
        float arms = Mathf.Clamp(10f * damage / (ranged ? Tuning.T.fighterRangedDps : Tuning.T.fighterMeleeDps), 0f, 16f);
        float armour = Mathf.Min(16f, 10f * Protection(p) / Tuning.T.fighterArmour);

        // A single wound can reduce accuracy, movement, consciousness and mood together.
        // Take the largest impairment once. Likewise take only the strongest capacity bonus.
        float moving = p.health.capacities.GetLevel(PawnCapacityDefOf.Moving);
        float condition = Mathf.Max(1f - p.health.summaryHealth.SummaryHealthPercent, p.health.hediffSet.PainTotal,
            1f - moving, 1f - p.health.capacities.GetLevel(PawnCapacityDefOf.Consciousness));
        float penalty = Mathf.Max(0f, trained - aim, condition * 20f);
        float bonus = Mathf.Max(0f, aim - trained, (moving - 1f) * 10f);
        // No dodging while firing. Subtract the ordinary dodge at this skill to avoid a second skill bonus.
        if (!ranged && StatDefOf.MeleeDodgeChance.postProcessCurve is { } dodge)
        {
            float extra = p.GetStatValue(StatDefOf.MeleeDodgeChance) - dodge.Evaluate(level);
            bonus = Mathf.Max(bonus, extra * 25f);
            penalty = Mathf.Max(penalty, -extra * 25f);
        }
        string remedy = null;
        void Need(float? fraction, float cost, string help)
        {
            float loss = cost * Mathf.InverseLerp(0.35f, 0f, fraction ?? 1f);
            if (loss > penalty) { penalty = loss; remedy = help; }
        }
        Need(p.needs?.food?.CurLevelPercentage, 10f, "LW_Fighter_Eat");
        Need(p.needs?.rest?.CurLevelPercentage, 10f, "LW_Fighter_Rest");
        Need(p.needs?.mood?.CurLevelPercentage, 6f, "LW_Fighter_Mood");

        float toughness = Mathf.Clamp(10f * (1f - p.GetStatValue(StatDefOf.IncomingDamageFactor)), -8f, 8f);
        float score = trained + arms + armour + toughness + Mathf.Min(6f, bonus) - penalty;
        // Another mod's stat may not be a number. Added to a garrison, it would spread to the treasury and the save.
        if (!float.IsFinite(score)) throw new System.ArithmeticException("The battle score is not a number.");
        // A missing limb or eye comes first, even if the remaining gear already reaches the cap.
        string advice = MissingPart(p.health.hediffSet);
        if (advice == null && score >= BestScore - 0.5f) advice = "LW_Fighter_Ready";
        if (advice == null && penalty > 0f && penalty >= 16f - Mathf.Min(trained, arms, armour))
            advice = remedy ?? (p.health.hediffSet.hediffs.Any(CanRecover) ? "LW_Fighter_Recover" : null);
        if (advice == null && arms <= armour && arms <= trained)
        {
            if (blocked) advice = "LW_Fighter_Shield";
            else advice = weapon == null && arms == 0f ? "LW_Fighter_Arm" : "LW_Fighter_Weapon";
        }
        advice ??= armour <= trained ? "LW_Fighter_Armour" : ranged ? "LW_Fighter_Shooting" : "LW_Fighter_Melee";
        return new FighterRisk(score, advice);
    }

    private static bool CanRecover(Hediff h)
    {
        if (h is Hediff_Injury injury) return injury.CanHealNaturally();
        if (h is Hediff_Addiction addiction) return addiction.Need?.CurCategory == DrugDesireCategory.Withdrawal;
        if (h.def.chronic || h.IsPermanent()) return false;
        // An unrelated temporary effect (e.g. a stimulant) need not be the cause of poor mobility.
        if (h.PainOffset <= 0f && h.SummaryHealthPercentImpact <= 0f
            && h.CapMods?.Any(m => m.offset < 0f || m.postFactor < 1f || m.setMax < 1f) != true) return false;
        return h.def == HediffDefOf.BloodLoss || h.def.PossibleToDevelopImmunityNaturally()
            || h.TryGetComp<HediffComp_Disappears>() != null
            || h.TryGetComp<HediffComp_SeverityPerDay>()?.SeverityChangePerDay() < 0f;
    }

    private static string MissingPart(HediffSet health)
    {
        // The game's list skips replacements and their children (no missing hand under a bionic arm).
        foreach (var missing in health.GetMissingPartsCommonAncestors())
        {
            switch (missing.Part.def.defName)
            {
                case "Shoulder":
                case "Arm": return "LW_Fighter_NewArm";
                case "Leg": return "LW_Fighter_NewLeg";
                case "Hand": return "LW_Fighter_NewHand";
                case "Foot": return "LW_Fighter_NewFoot";
                case "Eye": return "LW_Fighter_NewEye";
            }
        }
        return null;
    }

    private static float ImplantDamage(Pawn p) => BestMeleeDamage(p, p.health.hediffSet.GetHediffsVerbs());

    private static float BestMeleeDamage(Pawn p, List<Verb> attacks)
    {
        float best = 0f;
        foreach (Verb attack in attacks)
        {
            var props = attack.verbProps;
            if (!attack.IsMeleeAttack || props.meleeDamageDef?.harmsHealth == false || !attack.IsStillUsableBy(p)) continue;
            best = Mathf.Max(best, props.AdjustedMeleeDamageAmount(attack, p) / Mathf.Max(0.1f, props.AdjustedCooldown(attack, p)));
        }
        return best;
    }

    private static float WeaponDamage(Pawn p, ThingWithComps weapon, out bool ranged, out bool blocked)
    {
        ranged = blocked = false;
        if (weapon == null) return ImplantDamage(p);
        if (!weapon.def.IsRangedWeapon)
        {
            // Keep the game's average except when it includes non-damaging attacks.
            var attacks = p.equipment.PrimaryEq?.AllVerbs;
            // The game divides zero by zero for a held item without melee attacks (some mods have them).
            if (attacks?.Any(v => v.IsMeleeAttack) != true) return ImplantDamage(p);
            if (attacks.Any(v => v.IsMeleeAttack && v.verbProps.meleeDamageDef?.harmsHealth == false))
                return Mathf.Max(BestMeleeDamage(p, attacks), ImplantDamage(p));
            return weapon.GetStatValue(StatDefOf.MeleeWeapon_AverageDPS);
        }
        Verb verb = p.equipment.PrimaryEq?.PrimaryVerb;
        if (verb == null) return ImplantDamage(p);
        blocked = p.apparel?.WornApparel.Any(a => !a.AllowVerbCast(verb)) == true;
        // Score sustained attacks. A disposable launcher cannot keep firing throughout a battle.
        if (blocked || verb is Verb_ShootOneUse or Verb_LaunchProjectileStaticOneUse || CeCompat.OneUseVerb(verb.GetType()))
            return ImplantDamage(p);
        var props = verb.verbProps;
        var shot = (verb is Verb_LaunchProjectile launcher ? launcher.Projectile : props.defaultProjectile)?.projectile;
        if ((shot?.damageDef ?? props.beamDamageDef)?.harmsHealth == false) return ImplantDamage(p);
        ranged = true;
        float cycle = verb.WarmupTime * p.GetStatValue(StatDefOf.AimingDelayFactor) + props.AdjustedCooldown(verb, p)
            + ((verb.BurstShotCount - 1) * verb.TicksBetweenBurstShots).TicksToSeconds();
        // Non-projectile mod verbs may only expose accuracy and timing. Assume an ordinary hit in that case.
        float damage = shot?.GetDamageAmount(weapon) ?? 10;
        // Use the weapon's own range. EffectiveRange would apply the weather on the colony map.
        float range = props.range * weapon.GetStatValue(StatDefOf.RangedWeapon_RangeMultiplier);
        float accuracy = props.GetHitChanceFactor(weapon, Mathf.Min(18f, range));
        return damage * verb.BurstShotCount * accuracy / Mathf.Max(0.1f, cycle);
    }

    // As in the Gear tab, weight each part by coverage and apply each layer only to what gets through.
    private static float Protection(Pawn p)
    {
        // CE measures sharp in mm RHA and blunt in MPa. Match a steel vest (8, 12) to
        // vanilla flak (1, 0.36) before applying the same coverage and layering rules.
        bool ce = CeCompat.Expected;
        float Exposure(Thing item, StatDef stat)
        {
            float rating = item.GetStatValue(stat);
            if (ce) rating *= stat == StatDefOf.ArmorRating_Sharp ? 1f / 8f : 0.36f / 12f;
            return 1f - Mathf.Clamp01(rating / 2f);
        }
        float naturalSharp = Exposure(p, StatDefOf.ArmorRating_Sharp), naturalBlunt = Exposure(p, StatDefOf.ArmorRating_Blunt);
        var layers = p.apparel?.WornApparel.Select(a => (cover: a.def.apparel,
            sharp: Exposure(a, StatDefOf.ArmorRating_Sharp), blunt: Exposure(a, StatDefOf.ArmorRating_Blunt))).ToArray() ?? [];
        float total = 0f;
        foreach (var part in p.RaceProps.body.AllParts)
        {
            float sharp = naturalSharp, blunt = naturalBlunt;
            foreach (var layer in layers)
                if (layer.cover.CoversBodyPart(part))
                {
                    sharp *= layer.sharp;
                    blunt *= layer.blunt;
                }
            total += part.coverageAbs * (2f - sharp - blunt);
        }
        return total;
    }

    internal TaggedString Chances => "LW_Fighter_Chances".Translate(Unhurt, Wounded, Dead);

    // Describe the nearest anchor. The actual gain varies continuously within each band.
    private string HelpKey => score < OrdinaryScore / 2f ? "LW_Fighter_HelpLittle"
        : score < (OrdinaryScore + BestScore) / 2f ? "LW_Fighter_HelpWell" : "LW_Fighter_HelpGreatly";
    internal TaggedString ContractOutlook => Chances + "\n" + HelpKey.Translate();

    internal static TaggedString Forecast(Pawn p, bool guard)
    {
        var risk = For(p);
        TaggedString odds = guard ? "LW_Fighter_Defence".Translate(risk.Chances, risk.Defeat.Chances) : risk.ContractOutlook;
        return "LW_Fighter_Outlook".Translate(odds, risk.advice.Translate());
    }
}

/// <summary>Keep the original letter in the save. Reopening it after changing gear refreshes the estimate,
/// including for an offer from an earlier version.</summary>
public abstract class ChoiceLetter_Fighter : ChoiceLetter
{
    protected abstract Pawn Fighter { get; }
    internal TaggedString OfferText => !ArchivedOnly && Fighter is { Spawned: true, Dead: false } pawn
        ? Text + FighterRisk.Forecast(pawn, this is ChoiceLetter_CallHome) : Text;

    protected override string GetMouseoverText() => OfferText.Resolve();

    public override void OpenLetter()
    {
        TaggedString original = Text;
        Text = OfferText;
        try { base.OpenLetter(); }
        finally { Text = original; }
    }
}
