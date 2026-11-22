using System.Collections.Generic;
using RimWorld;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// A held town's client went to war with a faction that is no enemy of the colony: stand with the town (the enemy becomes the colony's enemy too) or
    /// stand aside. Keeps ids only, so it survives a save and re-checks everything on each click (see <see cref="Tributaries.StandWith"/>); unanswered, the colony stands aside.
    /// </summary>
    public class ChoiceLetter_TributaryWar : ChoiceLetter
    {
        public int recordId = -1, warId = -1, enemyFactionId = -1;
        /// <summary>Answered, or lapsed: nothing more is done for this letter (a letter that times out or is dismissed unanswered stands aside, once).</summary>
        public bool answered;

        public override bool CanDismissWithRightClick => false;

        public override IEnumerable<DiaOption> Choices
        {
            get
            {
                if (ArchivedOnly || answered)
                {
                    yield return Option_Close;
                    yield break;
                }
                string town = Tributaries.RecordById(recordId)?.townName ?? "?";
                var with = new DiaOption("LW_TributaryWar_StandWith".Translate(town))
                {
                    action = () =>
                    {
                        Tributaries.StandWith(this);
                        Find.LetterStack.RemoveLetter(this);
                    },
                    resolveTree = true,
                };
                string cannot = Tributaries.CannotStandWith(this);
                if (cannot != null) with.Disable(cannot);
                yield return with;
                yield return new DiaOption("LW_TributaryWar_StandAside".Translate())
                {
                    action = () =>
                    {
                        Tributaries.StandAside(this);
                        Find.LetterStack.RemoveLetter(this);
                    },
                    resolveTree = true,
                };
                yield return Option_Postpone;
            }
        }

        public override void Removed()
        {
            base.Removed();
            Tributaries.WarLetterUnanswered(this);
        }

        /// <summary>The letter is answered without its default (the save is being prepared for removal, say): nothing fires when it leaves the stack.</summary>
        public void MarkAnswered() => answered = true;

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref recordId, "recordId", -1);
            Scribe_Values.Look(ref warId, "warId", -1);
            Scribe_Values.Look(ref enemyFactionId, "enemyFactionId", -1);
            Scribe_Values.Look(ref answered, "answered");
        }
    }

    /// <summary>
    /// A war band is marching on a held town: pay for defenders (silver from the colony's stores buys garrison and steadies the town's people), or leave
    /// them to it. Keeps ids only and re-checks on each click; unanswered, the town is left alone and nothing changes.
    /// </summary>
    public class ChoiceLetter_TributaryThreat : ChoiceLetter
    {
        public int recordId = -1, bandId = -1, price;
        public float needed;
        /// <summary>Answered, or lapsed: nothing more is done for this letter.</summary>
        public bool answered;

        public override bool CanDismissWithRightClick => false;

        public override IEnumerable<DiaOption> Choices
        {
            get
            {
                if (ArchivedOnly || answered)
                {
                    yield return Option_Close;
                    yield break;
                }
                var pay = new DiaOption("LW_TributaryThreat_Pay".Translate(price))
                {
                    action = () =>
                    {
                        Tributaries.PayDefenders(this);
                        Find.LetterStack.RemoveLetter(this);
                    },
                    resolveTree = true,
                };
                string cannot = Tributaries.CannotPayDefenders(this);
                if (cannot != null) pay.Disable(cannot);
                yield return pay;
                yield return new DiaOption("LW_TributaryThreat_Leave".Translate())
                {
                    action = () =>
                    {
                        Tributaries.LeaveThem(this);
                        Find.LetterStack.RemoveLetter(this);
                    },
                    resolveTree = true,
                };
                yield return Option_Postpone;
            }
        }

        /// <summary>Unanswered is leaving them to it: nothing changes.</summary>
        public override void Removed()
        {
            base.Removed();
            answered = true;
        }

        /// <summary>The letter is answered without anything done (the save is being prepared for removal, say).</summary>
        public void MarkAnswered() => answered = true;

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref recordId, "recordId", -1);
            Scribe_Values.Look(ref bandId, "bandId", -1);
            Scribe_Values.Look(ref price, "price");
            Scribe_Values.Look(ref needed, "needed");
            Scribe_Values.Look(ref answered, "answered");
        }
    }
}
