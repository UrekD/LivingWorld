using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>The colony acts on the world: an envoy walks to a faction's nearest town with an offer of peace (with a
    /// gift), a call to arms or a tribute demand; the answer is decided on arrival and the envoy walks back.</summary>
    public static partial class PlayerDiplomacy
    {
        public const int CooldownTicks = GenDate.TicksPerDay * 15;
        /// <summary>After a tribute was paid, the next demand to the same faction waits this long.</summary>
        public const int TributeCooldownTicks = GenDate.TicksPerDay * 30;
        public static int StatAnswers;
        /// <summary>Tests: the answers to peace envoys (the walking envoy counts apart from hires' envoys answering meanwhile).</summary>
        public static int StatPeaceAnswers;
        /// <summary>Tests: force every answer to yes or no.</summary>
        public static bool? TestOutcome;

        internal static bool Roll(float chance) => TestOutcome ?? Rand.Chance(chance);

        public static bool IsPlayerMission(EnvoyMission m) => m >= EnvoyMission.PlayerPeace;

        public static bool Enabled => LivingWorldMod.Settings.simulateDiplomacy && LivingWorldMod.Settings.worldParties && PartyBudget.CanMake(LWPartyDefOf.LW_Envoy);

        /// <summary>A goodwill situation (ideology, …) holds the faction below the line where hostility ends.</summary>
        public static bool PeaceCapped(Faction f) => Find.GoodwillSituationManager.GetMaxGoodwill(f) < 0;

        internal static bool LivePreviewTown(Settlement town, Faction owner) =>
            town is { Spawned: true, Destroyed: false } && town.Faction == owner && Invitations.TrySurfaceTile(town.Tile, out _);

        internal static Map DeskHome() => Neighbourhood.SettlementHome();

        /// <summary>Why the colony cannot send an envoy to this faction now (null: it can).</summary>
        public static string CannotSend(Faction f) => CannotSend(f, DeskHome());

        private static string CannotSend(Faction f, Map home)
        {
            // Off in this save (prepared for removing the mod, or diplomacy/parties switched off): no new world parties.
            if (PartyBudget.PlayerBlocker() is string blocker) return blocker;
            if (!Enabled) return "LW_Dipl_Off".Translate();
            if (home == null) return "LW_Dipl_NoColony".Translate();
            if (f == null || f.IsPlayer || f.defeated || !f.HasGoodwill || f.def.permanentEnemy) return "LW_Dipl_NoTalk".Translate();
            FactionState fs = LivingWorldComponent.Instance.ExistingStateFor(f);
            return EnvoyBlocker(f, fs) ?? (Destination(f, home) == null ? "LW_Dipl_NoRoute".Translate().Resolve() : null);
        }

        internal static string EnvoyBlocker(Faction f, FactionState fs)
        {
            if (PartyBudget.PlayerBlocker() is string blocker) return blocker;
            if (fs == null || fs.settlements.Count == 0) return "LW_Dipl_NoTowns".Translate();
            if (EnvoyTo(f) is WorldParty envoy) return EnvoyStatus(envoy);
            int wait = fs.lastPlayerEnvoyTick + CooldownTicks - Find.TickManager.TicksGame;
            if (wait > 0) return "LW_Dipl_Cooldown".Translate(wait.ToStringTicksToPeriod());
            return null;
        }

        /// <summary>The colony's envoy dealing with this faction (going there or coming back), if any; a mercenary on
        /// contract and a colonist abroad are not envoys and do not block a new one.</summary>
        public static WorldParty EnvoyTo(Faction f)
        {
            foreach (WorldParty p in WorldParty.All)
                if (p != null && p.kind == LWPartyDefOf.LW_Envoy && p.Faction == Faction.OfPlayer && p.targetFactionId == f.loadID && p.mission != (byte)EnvoyMission.PlayerMercenary && !Abroad.IsAbroadMission((EnvoyMission)p.mission) && !p.Destroyed) return p;
            return null;
        }

        /// <summary>"Your envoy (peace offer) reaches Tarn in 9 hours" / "… is coming home with 300 silver, back in 5 hours".</summary>
        public static string EnvoyStatus(WorldParty p, bool openMatters = false)
        {
            string Fallback() => !openMatters ? "LW_Dipl_EnvoyAlreadyThere".Translate().Resolve()
                : LivingWorldComponent.Instance?.FactionById(p.targetFactionId) is Faction to ? "LW_Dipl_EnvoyStillOnTheWay".Translate(to.Name.Named("FACTION")).Resolve()
                : "LW_Dipl_EnvoyOnTheWay".Translate().Resolve();
            if (AnimalsHome.Is(p)) return AnimalsHome.Status(p);
            if (p.AwaitingPayment) return "LW_Audit_Held".Translate(p.ID.Named("PARTY"), p.silver.Named("SILVER"));
            bool returning = p.phase == PartyPhase.Returning;
            var missionKind = (EnvoyMission)p.mission;
            var goal = returning ? p.Origin : p.Destination as Settlement;
            if (!(returning || p.phase == PartyPhase.Outbound) || !p.Spawned
                || !IsPlayerMission(missionKind) || !System.Enum.IsDefined(missionKind)
                || !LivePreviewTown(goal, returning ? Faction.OfPlayer : LivingWorldComponent.Instance?.FactionById(p.targetFactionId)))
                return Fallback();
            int ticks = p.EstimateArrivalForKnownDestination(goal.Tile);
            if (ticks < 0)
                return Fallback();
            string mission = ("LW_Dipl_MissionShort_" + missionKind).Translate().Resolve();
            string eta = ticks.ToStringTicksToPeriod();
            if (!returning) return "LW_Dipl_EnvoyGoing".Translate(mission, goal.Label, eta).Resolve();
            return (p.silver >= 1f ? "LW_Dipl_EnvoyReturningSilver".Translate(mission, Mathf.RoundToInt(p.silver), eta) : "LW_Dipl_EnvoyReturning".Translate(mission, eta)).Resolve();
        }

        /// <summary>The faction's town the envoy walks to: the nearest one the colony can reach.</summary>
        public static Settlement Destination(Faction f, Map home) =>
            Destination(f, home, LivingWorldComponent.Instance.ExistingStateFor(f), preview: false);

        internal static Settlement Destination(Faction f, Map home, FactionState fs, bool preview)
        {
            Settlement best = null;
            float bestD = float.MaxValue;
            if (fs == null) return null;
            foreach (CompSettlementLife s in fs.settlements)
            {
                Settlement town = s?.Settlement;
                if (town == null || town.Faction != f || !s.Active
                    || (preview ? !LivePreviewTown(town, f) : town.Tile.Layer != home.Tile.Layer)) continue;
                float d = Find.WorldGrid.ApproxDistanceInTiles(home.Tile, town.Tile);
                if (d < bestD && Find.WorldReachability.CanReach(home.Tile, town.Tile))
                {
                    bestD = d;
                    best = town;
                }
            }
            return best;
        }

        /// <summary>What the colony could field as other factions see it: its fighters' combat power (colonists, mechs),
        /// not the storyteller's threat points, which grow with difficulty settings and would make bullying cheaper.</summary>
        internal static float ColonyPoints() => ColonyPoints(DeskHome());

        private static float ColonyPoints(Map home)
        {
            float might = 0f;
            if (home != null)
                foreach (Pawn p in home.mapPawns.PawnsInFaction(Faction.OfPlayer))
                    if (p.Spawned && !p.Downed && !p.Dead && (p.IsFreeColonist || p.RaceProps.IsMechanoid)) might += Mathf.Max(30f, p.kindDef.combatPower) * 2f;
            return Mathf.Max(100f, might);
        }

        // ---- Call to arms ------------------------------------------------------------------------------------

        /// <summary>Enemies of the colony an ally could be asked to march against.</summary>
        public static IEnumerable<Faction> CallToArmsTargets(Faction ally) => CallToArmsTargets(ally, preview: false);

        internal static IEnumerable<Faction> CallToArmsTargets(Faction ally, bool preview)
        {
            if (ally.PlayerRelationKind != FactionRelationKind.Ally) yield break;
            foreach (FactionState fs in LivingWorldComponent.Instance.factionStates)
                if ((!preview || PreviewEnemy(ally, fs)) && CallToArmsValid(ally, fs?.faction)) yield return fs.faction;
        }

        internal static bool PreviewEnemy(Faction contact, FactionState state) =>
            state?.faction is { def: not null, IsPlayer: false } enemy && enemy != contact
            && LivingWorldComponent.Instance.ExistingStateFor(enemy) == state
            && enemy.RelationWith(Faction.OfPlayer, allowNull: true) != null
            && contact.RelationWith(enemy, allowNull: true) != null;

        /// <summary>The ally can still be asked to march on this enemy (checked when asking and again on arrival).</summary>
        public static bool CallToArmsValid(Faction ally, Faction enemy)
        {
            if (ally == null || enemy == null || enemy == ally || enemy.defeated || ally.defeated) return false;
            if (ally.PlayerRelationKind != FactionRelationKind.Ally || !enemy.HostileTo(Faction.OfPlayer)) return false;
            if (!(LivingWorldComponent.Instance.ExistingStateFor(enemy)?.settlements.Count > 0)) return false;
            // An ally does not turn on its own allies.
            return enemy.def.permanentEnemy || ally.RelationKindWith(enemy) != FactionRelationKind.Ally;
        }

        public static float CallToArmsChance(Faction ally, Faction enemy)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            FactionState a = comp.ExistingStateFor(ally), e = comp.ExistingStateFor(enemy);
            if (a == null || e == null) return 0f;
            float atWar = ally.HostileTo(enemy) ? 0.35f : 0f;
            float stronger = a.strength >= e.strength ? 0.15f : -0.15f;
            float grudge = Mathf.Min(0.3f, Diplomacy.GrudgeAgainst(a, enemy) / 150f);
            return Mathf.Clamp(0.3f + 0.3f * (a.TraitFactor(t => t.warPropensity) - 1f) - 0.6f * a.warWeariness + atWar + stronger + grudge, 0.05f, 0.95f);
        }

        // ---- Tribute -----------------------------------------------------------------------------------------

        public static bool CanDemandTribute(Faction f)
        {
            FactionState fs = LivingWorldComponent.Instance.ExistingStateFor(f);
            return fs != null && !Tributaries.IsClient(f) && f.PlayerRelationKind != FactionRelationKind.Ally && fs.strength < ColonyPoints() * 1.5f
                   && Find.TickManager.TicksGame - fs.lastPlayerTributeTick >= TributeCooldownTicks && TributeAmount(f) > 0;
        }

        public static int TributeAmount(Faction f)
        {
            FactionState fs = LivingWorldComponent.Instance.ExistingStateFor(f);
            if (fs == null || fs.treasury < 50f) return 0;
            int steps = Mathf.RoundToInt(Mathf.Clamp(fs.treasury * 0.15f, 100f, 2000f) / 50f);
            return Mathf.Min(steps, Mathf.FloorToInt(fs.treasury / 50f)) * 50;
        }

        public static float TributeChance(Faction f)
        {
            FactionState fs = LivingWorldComponent.Instance.ExistingStateFor(f);
            if (fs == null) return 0f;
            float weak = Mathf.Clamp01(1f - fs.strength / (ColonyPoints() * 1.5f));
            float grudge = Diplomacy.GrudgeAgainst(fs, Faction.OfPlayer) / 150f; // every tribute paid makes the next one harder
            return Mathf.Clamp(0.15f + 0.6f * weak - 0.3f * (fs.TraitFactor(t => t.warPropensity) - 1f) + 0.2f * fs.warWeariness - grudge, 0.05f, 0.85f);
        }

        // ---- Sending and answers -----------------------------------------------------------------------------

        /// <param name="dest">The town the envoy walks to (default: the faction's nearest one the colony can reach).</param>
        /// <param name="recordId">The record the envoy works for (a hire contract; the town of a rising), kept on the party.</param>
        public static WorldParty Send(Faction f, EnvoyMission mission, int gift = 0, Faction enemy = null, Settlement dest = null, int recordId = -1)
        {
            Map home = DeskHome();
            if (CannotSend(f, home) != null || mission == EnvoyMission.PlayerTribute && !CanDemandTribute(f)) return null;
            dest ??= Destination(f, home);
            if (!WorldParty.Owned(dest, f) || !PartyBudget.CanLaunchPlayer(LWPartyDefOf.LW_Envoy)) return null;
            if (gift > 0)
            {
                if (Demands.ColonySilver(home) < gift) return null;
                if (!Demands.TakeColonySilver(home, gift).Full)
                {
                    MessageLines.Send("LW_PaymentInterrupted".Translate(), MessageTypeDefOf.RejectInput, historical: false);
                    return null;
                }
            }
            WorldParty p = WorldParty.Launch(LWPartyDefOf.LW_Envoy, Faction.OfPlayer, (Settlement)home.Parent, dest);
            p.targetFactionId = f.loadID;
            p.secondFactionId = enemy?.loadID ?? -1;
            p.mission = (byte)mission;
            p.silver = gift;
            p.recordId = recordId;
            p.strength = 10f;
            LivingWorldComponent.Instance.StateFor(f).lastPlayerEnvoyTick = Find.TickManager.TicksGame;
            MessageLines.Send("LW_Dipl_EnvoySent".Translate(dest.Label, f.Name, p.TicksToArrive().ToStringTicksToPeriod()), new LookTargets(p), MessageTypeDefOf.NeutralEvent, historical: false);
            return p;
        }

        /// <summary>The envoy reached the faction's town: they answer, and the envoy walks home (or not).</summary>
        public static void Answer(WorldParty p)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Faction f = comp.FactionById(p.targetFactionId);
            if (f == null || f.defeated || p.Destination is not Settlement host || !WorldParty.Owned(host, f))
            {
                // The hire that would have been answered is over, and holds no slot while the envoy walks home with the silver.
                if ((EnvoyMission)p.mission == EnvoyMission.PlayerHireBand) HiredBands.Notify_EnvoyTurnedBack(p, f == null || f.defeated);
                else if ((EnvoyMission)p.mission == EnvoyMission.PlayerMercenary) Mercenaries.TellTurnedBack(p, "LW_Merc_TurnedBack");
                p.TurnBack();
                return;
            }
            FactionState fs = comp.StateFor(f);
            StatAnswers++;
            try
            {
                switch ((EnvoyMission)p.mission)
                {
                    case EnvoyMission.PlayerPeace:
                        StatPeaceAnswers++;
                        AnswerPeace(comp, p, f, fs);
                        break;
                    case EnvoyMission.PlayerCallToArms:
                        AnswerCallToArms(comp, p, f, fs, comp.FactionById(p.secondFactionId));
                        break;
                    case EnvoyMission.PlayerTribute:
                        AnswerTribute(comp, p, f, fs);
                        break;
                    case EnvoyMission.PlayerMercenary:
                        Mercenaries.Fight(comp, p, f);
                        break;
                    case EnvoyMission.PlayerWeregild:
                        AnswerWeregild(comp, p, f, fs);
                        break;
                    case EnvoyMission.PlayerHireBand:
                        HiredBands.Answer(comp, p, f, fs);
                        break;
                    case EnvoyMission.PlayerBackRising:
                        AnswerRising(comp, p, f, fs);
                        break;
                }
            }
            finally
            {
                // Answered is answered: after a failure on the way (another mod's patch on a letter, say) the envoy walks home and does not ask, fight or give a second time.
                if (!p.Destroyed) p.TurnBack();
            }
        }

        /// <summary>Goodwill raised to peace, the gift (if any) into the treasury, their vendettas called off, grievances and
        /// war weariness eased; false when something vanilla holds fast keeps them hostile.</summary>
        internal static bool MakePeace(LivingWorldComponent comp, Faction f, FactionState fs, int gift)
        {
            f.TryAffectGoodwillWith(Faction.OfPlayer, 5 - f.PlayerGoodwill, canSendMessage: false, canSendHostilityLetter: false, reason: LWHistoryDefOf.LW_MadePeace);
            if (f.HostileTo(Faction.OfPlayer)) return false;
            if (fs != null) fs.treasury += gift;
            Revenge.CancelAllFor(comp, f);
            if (fs != null)
            {
                foreach (Grievance g in fs.grievances)
                    if (g.otherFactionId == Faction.OfPlayer.loadID) g.amount *= 0.5f;
                fs.warWeariness *= 0.7f;
            }
            return true;
        }

        private static void AnswerPeace(LivingWorldComponent comp, WorldParty p, Faction f, FactionState fs)
        {
            int gift = Mathf.RoundToInt(p.silver);
            if (!f.HostileTo(Faction.OfPlayer))
            {
                Letter(p, "LW_Dipl_PeaceMootLabel", "LW_Dipl_PeaceMootText", f, LetterDefOf.NeutralEvent);
                return;
            }
            if (Roll(PeaceChance(f, gift)))
            {
                if (!MakePeace(comp, f, fs, gift))
                {
                    // Something vanilla holds fast (a quest): the offer cannot be taken up; the gift goes home.
                    Letter(p, "LW_Dipl_PeaceBlockedLabel", gift > 0 ? "LW_Dipl_PeaceBlockedText" : "LW_Dipl_PeaceBlockedTextNoGift", f, LetterDefOf.NeutralEvent);
                    return;
                }
                p.silver = 0f;
                Record(comp, LWChronicleDefOf.LW_PlayerPeace, f, gift);
                Letter(p, "LW_Dipl_PeaceYesLabel", gift > 0 ? "LW_Dipl_PeaceYesText" : "LW_Dipl_PeaceYesTextNoGift", f, LetterDefOf.PositiveEvent, gift);
                return;
            }
            // Refused. Treacherous hosts may keep the gift and the envoy.
            if (gift > 0 && fs != null && fs.TraitFactor(t => t.treatyKeeping) < 0.8f && Rand.Chance(0.35f))
            {
                p.silver = 0f;
                fs.treasury += gift;
                Letter(p, "LW_Dipl_EnvoyKilledLabel", "LW_Dipl_EnvoyKilledText", f, LetterDefOf.NegativeEvent, gift);
                Record(comp, LWChronicleDefOf.LW_PlayerEnvoyKilled, f, gift);
                p.Disband();
                return;
            }
            // They keep half the gift for the trouble of listening: asking again is not free.
            int kept = gift / 2;
            p.silver -= kept;
            if (fs != null) fs.treasury += kept;
            Letter(p, "LW_Dipl_PeaceNoLabel", gift > 0 ? "LW_Dipl_PeaceNoText" : "LW_Dipl_PeaceNoTextNoGift", f, LetterDefOf.NegativeEvent, kept);
        }

        /// <summary>The text for a call to arms that no longer stands: the cause where <see cref="CallToArmsValid"/> names one.</summary>
        private static string CallMootText(Faction ally, Faction enemy)
        {
            if (enemy == null || enemy.defeated || !(LivingWorldComponent.Instance.ExistingStateFor(enemy)?.settlements.Count > 0)) return "LW_Dipl_CallMootTextEnemyGone";
            if (ally.PlayerRelationKind != FactionRelationKind.Ally) return "LW_Dipl_CallMootTextNotAllies";
            if (!enemy.HostileTo(Faction.OfPlayer)) return "LW_Dipl_CallMootTextNotEnemy";
            return "LW_Dipl_CallMootText";
        }

        private static void AnswerCallToArms(LivingWorldComponent comp, WorldParty p, Faction ally, FactionState a, Faction enemy)
        {
            FactionState e = enemy == null ? null : comp.StateFor(enemy);
            if (a == null || e == null || !CallToArmsValid(ally, enemy) || !comp.CanAllocate)
            {
                Letter(p, "LW_Dipl_CallMootLabel", CallMootText(ally, enemy), ally, LetterDefOf.NeutralEvent, 0, enemy);
                return;
            }
            if (!Roll(CallToArmsChance(ally, enemy)))
            {
                Letter(p, "LW_Dipl_CallNoLabel", "LW_Dipl_CallNoText", ally, LetterDefOf.NegativeEvent, 0, enemy);
                return;
            }
            if (!ally.HostileTo(enemy))
            {
                if (Diplomacy.DeclareWar(comp, ally, enemy, "LW_WarCause_PlayerCall".Translate(Faction.OfPlayer.Name).Resolve(), idsForCaller: 1, causeKind: WarCauseKind.PlayerCall) == null)
                {
                    Letter(p, "LW_Dipl_CallMootLabel", "LW_Dipl_CallMootText", ally, LetterDefOf.NeutralEvent, 0, enemy);
                    return;
                }
            }
            // They march at once on the enemy town nearest the colony.
            Map home = DeskHome();
            CompSettlementLife target = null, from = null;
            float best = float.MaxValue;
            foreach (CompSettlementLife t in e.settlements)
            {
                if (!WorldParty.Owned(t.Settlement, enemy) || home == null) continue;
                float d = Find.WorldGrid.ApproxDistanceInTiles(home.Tile, t.Settlement.Tile);
                if (d < best)
                {
                    best = d;
                    target = t;
                }
            }
            best = float.MaxValue;
            if (target != null)
                foreach (CompSettlementLife s in a.settlements)
                {
                    if (!WorldParty.Owned(s.Settlement, ally) || s.garrison < 20f) continue;
                    float d = Find.WorldGrid.ApproxDistanceInTiles(s.Settlement.Tile, target.Settlement.Tile);
                    if (d < best && Find.WorldReachability.CanReach(s.Settlement.Tile, target.Settlement.Tile))
                    {
                        best = d;
                        from = s;
                    }
                }
            Diplomacy.AddGrudge(e, Faction.OfPlayer, 20f, "LW_Grudge_CalledAllies".Translate(ally.Name).Resolve());
            Record(comp, LWChronicleDefOf.LW_PlayerCallToArms, ally, 0, enemy);
            // A battle can itself write history. Complete the envoy's deed before sending the band.
            bool march = comp.CanAllocate && WorldParty.Owned(target?.Settlement, enemy) && Military.CanLaunchBand(ally, from, target) && !Military.HeldByThreat(target);
            if (march) Military.Attack(comp, a, from, target, from.garrison * 0.6f);
            Letter(p, march ? "LW_Dipl_CallYesLabel" : "LW_Dipl_CallYesNoArmyLabel", march ? "LW_Dipl_CallYesText" : "LW_Dipl_CallYesNoArmyText", ally, LetterDefOf.PositiveEvent, 0, enemy,
                target?.Settlement.Label);
        }

        /// <summary>A blood price for the faction's feuds: taken, the avengers renounce oaths; spurned, the silver comes home.</summary>
        private static void AnswerWeregild(LivingWorldComponent comp, WorldParty p, Faction f, FactionState fs)
        {
            int gift = Mathf.RoundToInt(p.silver);
            if (!Feuds.HasOpenFeud(f))
            {
                Letter(p, "LW_Dipl_WeregildMootLabel", "LW_Dipl_WeregildMootText", f, LetterDefOf.NeutralEvent, gift);
                return;
            }
            if (Roll(Feuds.BloodPriceChance(f)))
            {
                p.silver = 0f;
                if (fs != null) fs.treasury += gift;
                string names = Feuds.Settle(comp, f, gift);
                f.TryAffectGoodwillWith(Faction.OfPlayer, 5, canSendMessage: false, reason: LWHistoryDefOf.LW_MadePeace);
                Diplomacy.AddGrudge(fs, Faction.OfPlayer, -15f, "LW_Grudge_BloodPrice".Translate().Resolve());
                Letter(p, "LW_Dipl_WeregildYesLabel", "LW_Dipl_WeregildYesText", f, LetterDefOf.PositiveEvent, gift, town: names);
                return;
            }
            Letter(p, "LW_Dipl_WeregildNoLabel", "LW_Dipl_WeregildNoText", f, LetterDefOf.NegativeEvent, gift);
        }

        private static void AnswerTribute(LivingWorldComponent comp, WorldParty p, Faction f, FactionState fs)
        {
            int before = f.PlayerGoodwill;
            if (fs == null || !CanDemandTribute(f))
            {
                // Grown too strong (or friendly) meanwhile: they laugh.
                f.TryAffectGoodwillWith(Faction.OfPlayer, -10, canSendMessage: false, reason: LWHistoryDefOf.LW_DemandedTribute);
                Letter(p, "LW_Dipl_TributeNoLabel", "LW_Dipl_TributeNoText", f, LetterDefOf.NegativeEvent, loss: before - f.PlayerGoodwill);
                return;
            }
            int amount = TributeAmount(f);
            if (Roll(TributeChance(f)))
            {
                fs.treasury -= amount;
                p.silver += amount;
                f.TryAffectGoodwillWith(Faction.OfPlayer, -15, canSendMessage: false, reason: LWHistoryDefOf.LW_DemandedTribute);
                Diplomacy.AddGrudge(fs, Faction.OfPlayer, 15f, "LW_Grudge_Tribute".Translate().Resolve());
                Record(comp, LWChronicleDefOf.LW_PlayerTributePaid, f, amount);
                fs.lastPlayerTributeTick = Find.TickManager.TicksGame;
                Letter(p, "LW_Dipl_TributeYesLabel", "LW_Dipl_TributeYesText", f, LetterDefOf.PositiveEvent, amount, loss: before - f.PlayerGoodwill);
                return;
            }
            f.TryAffectGoodwillWith(Faction.OfPlayer, -25, canSendMessage: false, reason: LWHistoryDefOf.LW_DemandedTribute);
            Diplomacy.AddGrudge(fs, Faction.OfPlayer, 25f, "LW_Grudge_Tribute".Translate().Resolve());
            Record(comp, LWChronicleDefOf.LW_PlayerTributeRefused, f, amount);
            Letter(p, "LW_Dipl_TributeNoLabel", "LW_Dipl_TributeNoText", f, LetterDefOf.NegativeEvent, loss: before - f.PlayerGoodwill);
        }

        /// <summary>The envoy is home: whatever silver it carries (a refused gift, tribute) goes into the colony's stores.</summary>
        public static void Notify_Home(WorldParty p)
        {
            if (!p.TrySettleBalance(out _)) return;
            Map map = p.PlayerHome();
            // Mercenaries walk back in (with no home map they go on as a caravan when the party is removed).
            foreach (Pawn back in p.Disembark(map))
                MessageLines.Send("LW_Merc_Back".Translate(back.Named("PAWN")), back, MessageTypeDefOf.PositiveEvent);
        }

        /// <summary><paramref name="loss"/>: the goodwill this answer really cost, said when it cost any.</summary>
        private static void Letter(WorldParty p, string label, string text, Faction f, LetterDef def, int silver = 0, Faction other = null, string town = null, int loss = 0)
        {
            string at = p.Destination?.Label ?? p.originName ?? "?";
            TaggedString body = text.Translate(f.NameColored.Named("FACTION"), at.Named("TOWN"), silver.Named("SILVER"),
                (other?.NameColored ?? (TaggedString)"?").Named("ENEMY"), (town ?? "?").Named("TARGET"));
            if (loss > 0) body += "\n\n" + "LW_Dipl_GoodwillLost".Translate(f.NameColored.Named("FACTION"), loss.Named("LOSS"));
            Find.LetterStack.ReceiveLetter(label.Translate(f.Name), body, def, new LookTargets(p), f);
        }

        private static void Record(LivingWorldComponent comp, ChronicleEventDef def, Faction f, int silver, Faction other = null) =>
            comp.chronicle.Record(def, def.text.Formatted(Faction.OfPlayer.Name.Named("COLONY"), f.Name.Named("FACTION"), silver.Named("SILVER"),
                (other?.Name ?? "?").Named("ENEMY")).Resolve(), Faction.OfPlayer, f);
    }
}
