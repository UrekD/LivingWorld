using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    public enum AudienceProposal : byte { Gift, TradePact, MarchWithUs, SettleNearby }

    /// <summary>A visiting ruler's proposal follows their goal: a trade pact (prosper), a call to march against their
    /// enemy (conquer/avenge), founding a town (expand) or a gift (hold); accepting is rewarded, declining costs goodwill.</summary>
    public static class RulerAudience
    {
        public const int DeclineGoodwill = -6;
        /// <summary>For a promise to march with them; taken back when the time runs out (Story/Demands.cs).</summary>
        internal const int MarchGoodwill = 8;
        public const int TradePactDays = 60;

        public static AudienceProposal ProposalFor(LivingWorldComponent comp, FactionState fs, out Faction enemy, out Settlement target)
        {
            enemy = null;
            target = null;
            Map home = Neighbourhood.Home;
            switch (fs.goal)
            {
                case RulerGoalKind.Prosper:
                    return AudienceProposal.TradePact;
                case RulerGoalKind.Conquer:
                case RulerGoalKind.Avenge:
                    enemy = comp.FactionById(fs.goalTargetId);
                    if (enemy != null && !enemy.IsPlayer && !enemy.defeated && home != null)
                    {
                        target = NearestTown(comp, enemy, home.Tile);
                        if (target != null) return AudienceProposal.MarchWithUs;
                    }
                    return AudienceProposal.Gift;
                case RulerGoalKind.Expand:
                    return LivingWorldMod.Settings.allowExpansion && home != null && Expansion.TryFindSite(fs.faction, home.Tile, out _) ? AudienceProposal.SettleNearby : AudienceProposal.Gift;
                default:
                    return AudienceProposal.Gift;
            }
        }

        private static Settlement NearestTown(LivingWorldComponent comp, Faction f, PlanetTile tile)
        {
            Settlement best = null;
            float bestD = Demands.RangeFor(tile);
            foreach (CompSettlementLife s in comp.StateFor(f)?.settlements ?? new List<CompSettlementLife>())
            {
                if (!s.Active || s.Settlement.Faction != f || !SettlementOps.CanFall(s.Settlement) || Demands.Requested(comp, s.parent.ID)) continue;
                float d = Find.WorldGrid.ApproxDistanceInTiles(tile, s.Settlement.Tile);
                if (d < bestD)
                {
                    bestD = d;
                    best = s.Settlement;
                }
            }
            return best;
        }

        public static int GiftSilver(FactionState fs) => fs.treasury < 100f ? 0 : Mathf.RoundToInt(Mathf.Clamp(fs.treasury * 0.05f, 100f, 600f) / 10f) * 10;

        /// <summary>Sends the audience letter for an arriving ruler; a gift visit the treasury cannot pay gets a courtesy note.</summary>
        public static void Open(Pawn ruler, Faction f, Settlement home)
        {
            TestLastSkip = null;
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            FactionState fs = comp.StateFor(f);
            if (fs == null) { TestLastSkip = "no faction state"; return; }
            AudienceProposal proposal = ProposalFor(comp, fs, out Faction enemy, out Settlement target);
            if (proposal == AudienceProposal.Gift && GiftSilver(fs) == 0)
            {
                TestLastSkip = SkipGiftEmptyTreasury;
                PoorVisitNote(ruler, f, home);
                return;
            }
            var letter = (ChoiceLetter_RulerAudience)LetterMaker.MakeLetter(LWLetterDefOf.LW_RulerAudience);
            letter.Label = "LW_RulerVisitsLabel".Translate(f.LeaderTitle.CapitalizeFirst(), f.Name);
            string intro = "LW_RulerVisitsText".Translate(ruler.Named("PAWN"), f.LeaderTitle.Named("TITLE"), f.NameColored.Named("FACTION"), home.Label.Named("HOME"));
            string ask = ("LW_Audience_" + proposal).Translate(ruler.Named("PAWN"), (enemy?.NameColored ?? (TaggedString)"?").Named("ENEMY"), (target?.Label ?? "?").Named("TARGET"),
                GiftSilver(fs).Named("SILVER"), TradePactDays.Named("DAYS"), (-DeclineGoodwill).Named("GOODWILL"));
            letter.Text = intro + "\n\n" + ask;
            // Colonists with roots in the places this touches speak up.
            string voices = Voices(f, proposal, enemy, target, ruler.MapHeld ?? Neighbourhood.Home, out List<int> objectors, out List<int> supporters);
            if (voices != null) letter.Text += "\n\n" + voices;
            letter.objectors = objectors;
            letter.supporters = supporters;
            letter.lookTargets = ruler;
            letter.relatedFaction = f;
            letter.faction = f;
            letter.ruler = ruler;
            letter.hostMapId = ruler.MapHeld?.uniqueID ?? -1;
            letter.proposal = proposal;
            letter.enemyId = enemy?.loadID ?? -1;
            letter.targetId = target?.ID ?? -1;
            letter.giftSilver = GiftSilver(fs); // the amount the letter promises is the amount given
            letter.StartTimeout(GenDate.TicksPerDay * 2);
            Find.LetterStack.ReceiveLetter(letter);
            // Hosting a ruler is an occasion for the colonists.
            if (ruler.MapHeld is Map map)
                foreach (Pawn c in map.mapPawns.FreeColonistsSpawned) c.needs?.mood?.thoughts.memories.TryGainMemory(LWThoughtDefOf.LW_HostedRuler);
        }

        /// <summary>A gift visit whose treasury cannot pay still gets a word: a note without a decision.</summary>
        private static void PoorVisitNote(Pawn ruler, Faction f, Settlement home)
        {
            var letter = LetterMaker.MakeLetter("LW_RulerVisitsLabel".Translate(f.LeaderTitle.CapitalizeFirst(), f.Name),
                "LW_RulerVisitsPoorText".Translate(ruler.Named("PAWN"), f.LeaderTitle.Named("TITLE"), f.NameColored.Named("FACTION"), home.Label.Named("HOME")),
                LetterDefOf.PositiveEvent, f);
            letter.lookTargets = ruler;
            Find.LetterStack.ReceiveLetter(letter);
            if (ruler.MapHeld is Map map)
                foreach (Pawn c in map.mapPawns.FreeColonistsSpawned) c.needs?.mood?.thoughts.memories.TryGainMemory(LWThoughtDefOf.LW_HostedRuler);
        }

        /// <summary>Who in the colony cares: a colonist whose home town is the target of "march with us" objects;
        /// one whose home belongs to a trading faction supports it.</summary>
        private static string Voices(Faction f, AudienceProposal proposal, Faction enemy, Settlement target, Map map, out List<int> objectors, out List<int> supporters)
        {
            objectors = new List<int>();
            supporters = new List<int>();
            if (map == null) return null;
            var lines = new List<string>();
            foreach (Pawn c in map.mapPawns.FreeColonists)
            {
                PawnRoot root = Roots.Of(c);
                if (root == null) continue;
                if (proposal == AudienceProposal.MarchWithUs && (root.settlementId == target?.ID || (enemy != null && root.factionId == enemy.loadID)))
                {
                    objectors.Add(c.thingIDNumber);
                    lines.Add("LW_Audience_Objects".Translate(c.Named("PAWN"), root.settlementName.Named("HOME")).Resolve());
                }
                else if (proposal == AudienceProposal.TradePact && root.factionId == f.loadID)
                {
                    supporters.Add(c.thingIDNumber);
                    lines.Add("LW_Audience_Supports".Translate(c.Named("PAWN"), root.settlementName.Named("HOME")).Resolve());
                }
            }
            return lines.Count == 0 ? null : string.Join("\n", lines);
        }

        /// <summary>Where the audience is held: with the ruler, and once they left still at the home that hosted them.</summary>
        private static Map HostMap(ChoiceLetter_RulerAudience l) =>
            l.ruler?.MapHeld ?? Find.Maps.Find(m => m.uniqueID == l.hostMapId && m.IsPlayerHome) ?? Neighbourhood.Home;

        /// <summary>The colonists who spoke up remember what the colony decided.</summary>
        private static void Remember(ChoiceLetter_RulerAudience l, bool accepted)
        {
            Map map = HostMap(l);
            if (map == null) return;
            var spoke = new List<Pawn>();
            var homes = new List<string>();
            foreach (Pawn c in map.mapPawns.FreeColonists)
            {
                if (l.objectors.Contains(c.thingIDNumber))
                {
                    c.needs?.mood?.thoughts.memories.TryGainMemory(accepted ? LWThoughtDefOf.LW_BetrayedHome : LWThoughtDefOf.LW_StoodUpForHome);
                    if (!accepted)
                    {
                        spoke.Add(c);
                        string home = Roots.Of(c)?.settlementName ?? "?";
                        if (!homes.Contains(home)) homes.Add(home);
                    }
                }
                if (l.supporters.Contains(c.thingIDNumber) && accepted) c.needs?.mood?.thoughts.memories.TryGainMemory(LWThoughtDefOf.LW_PactWithHome);
            }
            if (spoke.Count > 0)
                Legends.AddEvent(spoke, "LW_Deed_SpokeForHome".Translate(homes.ToCommaList(useAnd: true)).Resolve());
        }

        internal static bool Live(ChoiceLetter_RulerAudience l) =>
            Hostages.EntryAllowed && !LivingWorldMod.PreparingForRemoval && l.faction is { defeated: false, def: not null } f &&
            LivingWorldComponent.Instance.FactionById(f.loadID) == f && Find.FactionManager.AllFactionsListForReading.Contains(f);

        public static void Accept(ChoiceLetter_RulerAudience l) => TryAccept(l);

        internal static bool TryAccept(ChoiceLetter_RulerAudience l) => Resolve(l) == OfferResult.Done;

        internal static OfferResult Resolve(ChoiceLetter_RulerAudience l)
        {
            if (l.answered) return OfferResult.Moot;
            // Only a failed placement on a still-pending gift may be retried.
            l.answered = true;
            if (!Live(l)) return OfferResult.Moot;
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Faction f = l.faction;
            FactionState fs = comp.ExistingStateFor(f);
            if (fs == null) return OfferResult.Moot;
            int goodwill;
            switch (l.proposal)
            {
                case AudienceProposal.TradePact:
                    fs.tradePactUntil = Find.TickManager.TicksGame + GenDate.TicksPerDay * TradePactDays;
                    foreach (CompSettlementLife s in fs.settlements)
                        if (s.Active && s.Settlement.Faction == f) s.fame = Mathf.Clamp(s.fame + 0.15f, -1f, 1f);
                    goodwill = 8;
                    break;
                case AudienceProposal.MarchWithUs:
                    Faction enemy = comp.FactionById(l.enemyId);
                    if (enemy == f || Commissions.IssuerTown(l.targetId, enemy) is not Settlement target ||
                        Demands.Requested(comp, l.targetId)) return OfferResult.Moot;
                    int reward = Mathf.RoundToInt(Mathf.Clamp(fs.treasury * 0.1f, 400f, 3000f) / 50f) * 50;
                    Demands.AddWarRequest(f, target, reward, 30).promised = true;
                    MessageLines.Send("LW_Audience_MarchAccepted".Translate(target.Label, reward), target, MessageTypeDefOf.PositiveEvent);
                    goodwill = MarchGoodwill;
                    break;
                case AudienceProposal.SettleNearby:
                    if (!LivingWorldMod.Settings.allowExpansion || Neighbourhood.Home is not Map home ||
                        SettlementOps.CapitalOf(f) is not Settlement capital ||
                        Commissions.IssuerTown(capital.ID, f) != capital ||
                        capital.GetComponent<CompSettlementLife>() is not CompSettlementLife cap ||
                        !Expansion.TryFindSite(f, home.Tile, out PlanetTile site)) return OfferResult.Moot;
                    float people = Mathf.Max(Tuning.T.minPopulation, cap.population * 0.08f);
                    Settlement town = Expansion.Settle(comp, f, capital, site, people);
                    if (town == null) return OfferResult.Moot;
                    cap.population -= people;
                    MessageLines.Send("LW_Audience_SettleAccepted".Translate(f.Name, town.Label), town, MessageTypeDefOf.PositiveEvent);
                    goodwill = 12;
                    break;
                case AudienceProposal.Gift:
                    Map map = HostMap(l);
                    int silver = l.giftSilver > 0 ? l.giftSilver : GiftSilver(fs);
                    if (map == null || map.Disposed || !Find.Maps.Contains(map) || !map.IsPlayerHome ||
                        silver <= 0 || !(fs.treasury >= silver)) return OfferResult.Moot;
                    if (!Commissions.PaySilver(map, silver))
                    {
                        if (!l.ArchivedOnly && !l.TimeoutPassed) l.answered = false;
                        return OfferResult.Retry;
                    }
                    fs.treasury -= silver;
                    goodwill = 5;
                    break;
                default:
                    return OfferResult.Moot;
            }
            Remember(l, accepted: true);
            f.TryAffectGoodwillWith(Faction.OfPlayer, goodwill, canSendMessage: true, reason: LWHistoryDefOf.LW_AcceptedProposal);
            StatAccepted++;
            return OfferResult.Done;
        }

        /// <summary>Why a proposal can no longer be taken up; asked after <see cref="Resolve"/>, which changed nothing then. Null: no reason to name.</summary>
        internal static string MootReason(ChoiceLetter_RulerAudience l)
        {
            if (!Live(l)) return null;
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            switch (l.proposal)
            {
                case AudienceProposal.MarchWithUs:
                    return (Commissions.IssuerTown(l.targetId, comp.FactionById(l.enemyId)) == null ? "LW_Moot_Target" : "LW_Moot_Requested").Translate().Resolve();
                case AudienceProposal.SettleNearby:
                    return "LW_Moot_Site".Translate().Resolve();
                case AudienceProposal.Gift:
                    return (HostMap(l) is { Disposed: false, IsPlayerHome: true } ? "LW_Moot_Silver" : "LW_Moot_Colony").Translate().Resolve();
                default:
                    return null;
            }
        }

        public static void Decline(ChoiceLetter_RulerAudience l)
        {
            Remember(l, accepted: false);
            l.faction?.TryAffectGoodwillWith(Faction.OfPlayer, DeclineGoodwill, canSendMessage: true, reason: LWHistoryDefOf.LW_DeclinedProposal);
        }

        public static int StatAccepted;
        /// <summary>Tests: why the last Open sent no audience letter (null = it sent one); a poor visit keeps it with its note.</summary>
        public static string TestLastSkip;
        /// <summary>The documented skip: a gift visit whose treasury cannot pay (GiftSilver == 0); the courtesy note still goes.</summary>
        public const string SkipGiftEmptyTreasury = "gift, empty treasury";
    }

    /// <summary>The ruler's proposal: accept or decline (a gift can only be accepted).</summary>
    public class ChoiceLetter_RulerAudience : ChoiceLetter
    {
        public Faction faction;
        public Pawn ruler;
        public AudienceProposal proposal;
        public int enemyId = -1, targetId = -1, giftSilver;
        /// <summary>The map the ruler came to (-1: a letter from before it was kept).</summary>
        public int hostMapId = -1;
        public bool answered;
        /// <summary>Colonists (thingIDNumber) who objected to / supported the proposal.</summary>
        public List<int> objectors = new List<int>(), supporters = new List<int>();

        public override bool CanDismissWithRightClick => false;

        public override IEnumerable<DiaOption> Choices
        {
            get
            {
                if (answered || ArchivedOnly || !RulerAudience.Live(this))
                {
                    yield return Option_Close;
                    yield break;
                }
                yield return new DiaOption(("LW_Audience_Accept_" + proposal).Translate())
                {
                    action = () =>
                    {
                        if (answered || ArchivedOnly || TimeoutPassed) return;
                        OfferResult result = RulerAudience.Resolve(this);
                        if (result == OfferResult.Retry)
                            MessageLines.Send("LW_Audience_GiftNoRoom".Translate(), MessageTypeDefOf.RejectInput, historical: false);
                        else VisitorPleas.Resolve(this, result, () => RulerAudience.MootReason(this));
                    },
                    resolveTree = true,
                };
                if (proposal != AudienceProposal.Gift)
                    yield return new DiaOption("LW_Audience_Decline".Translate(-RulerAudience.DeclineGoodwill))
                    {
                        action = () =>
                        {
                            if (answered || ArchivedOnly || !RulerAudience.Live(this)) return;
                            answered = true;
                            RulerAudience.Decline(this);
                            Find.LetterStack.RemoveLetter(this);
                        },
                        resolveTree = true,
                    };
                yield return Option_Postpone;
            }
        }

        /// <summary>Left unanswered until the ruler leaves: a gift is still given; a proposal counts as declined.</summary>
        public override void Removed()
        {
            base.Removed();
            if (answered) return;
            if (!RulerAudience.Live(this)) { answered = true; return; }
            if (proposal == AudienceProposal.Gift)
            {
                bool delivered = RulerAudience.TryAccept(this);
                answered = true;
                if (!delivered)
                    MessageLines.Send("LW_Audit_Gift".Translate(), MessageTypeDefOf.NeutralEvent);
                return;
            }
            answered = true;
            RulerAudience.Decline(this);
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_References.Look(ref faction, "faction");
            Scribe_References.Look(ref ruler, "ruler");
            Scribe_Values.Look(ref proposal, "proposal");
            Scribe_Values.Look(ref enemyId, "enemy", -1);
            Scribe_Values.Look(ref targetId, "target", -1);
            Scribe_Values.Look(ref hostMapId, "hostMap", -1);
            Scribe_Values.Look(ref answered, "answered");
            Scribe_Values.Look(ref giftSilver, "giftSilver");
            Scribe_Collections.Look(ref objectors, "objectors", LookMode.Value);
            Scribe_Collections.Look(ref supporters, "supporters", LookMode.Value);
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                // Older failed timeouts may still be unanswered in history.
                if (ArchivedOnly) answered = true;
                objectors ??= new List<int>();
                supporters ??= new List<int>();
            }
        }
    }
}
