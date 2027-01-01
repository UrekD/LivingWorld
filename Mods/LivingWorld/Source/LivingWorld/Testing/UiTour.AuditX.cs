using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing;

public static partial class UiTour
{
    [HarmonyPatch(typeof(UiTour), nameof(Build))]
    private static class AuditDepartures
    {
        private static bool Prepare() => AuditSettings.Prepare();
        internal static ChoiceLetter_CallHome call;
        internal static DiaOption drawn;

        private static void Postfix()
        {
            steps.Add(("audit-guard-full", Guard));
            steps.Add(("audit-merc", MercenaryPlea));
        }

        // A plea for a fighter is no order: its text names the town, the pay and the days instead of the five terms lines.
        private static void MercenaryPlea()
        {
            string home = null, pay = null, days = null;
            OpenNoticeLetter(life =>
            {
                var town = life.Settlement;
                var fighter = Mercenaries.BestFighter(Neighbourhood.Home) ?? throw new InvalidOperationException("X1 no spare colonist");
                var plea = (ChoiceLetter_VisitorPlea)LetterMaker.MakeLetter(LWLetterDefOf.LW_VisitorPlea);
                plea.asker = fighter;
                plea.faction = plea.relatedFaction = town.Faction;
                plea.kind = PleaKind.Mercenary;
                plea.homeId = town.ID;
                plea.map = fighter.Map;
                plea.lookTargets = new LookTargets(fighter);
                plea.silver = Mercenaries.PayFor(fighter.Map);
                plea.Label = "LW_Plea_MercenaryLabel".Translate(town.Label);
                int away = Mathf.RoundToInt(Abroad.PartyEta(fighter, town) / (float)GenDate.TicksPerDay);
                plea.Text = "LW_Plea_MercenaryText".Translate(town.Label.Named("HOME"), town.Faction.NameColored.Named("FACTION"),
                    fighter.Named("PAWN"), plea.silver.Named("SILVER"), (away * 2).Named("DAYS"), away.Named("GOING"), away.Named("BACK"));
                (home, pay, days) = (town.Label, $"{plea.silver} silver", $"{away * 2} day");
                Find.LetterStack.ReceiveLetter(plea);
                return plea;
            }, text => text.Contains(home) && text.Contains(pay) && text.Contains(days), "the mercenary letter does not name the town, the pay and the days away");
        }

        private static void Guard()
        {
            CloseDialogs();
            Find.MainTabsRoot.EscapeCurrentTab(false);
            Map home = Neighbourhood.Home;
            var pawn = home.mapPawns.FreeColonistsSpawned.First(p => Abroad.CanSend(p, true) && Abroad.Spare(p));
            var towns = LivingWorldComponent.Instance.activeSettlements.Where(x => x.Active).Select(x => x.Settlement);
            var town = towns.First(t => !t.Faction.HostileTo(Faction.OfPlayer) && Find.WorldReachability.CanReach(home.Tile, t.Tile));
            var enemy = towns.First(t => t.Faction.HostileTo(town.Faction));
            var settings = LivingWorldMod.Stored;
            var old = (settings.maxParties, settings.worldParties, Abroad.TestAlwaysInTime, Find.TickManager.CurTimeSpeed);
            WorldParty band = null, trip = null;
            drawn = null;
            HoldTraceFixture(() =>
            {
                (settings.maxParties, settings.worldParties, Abroad.TestAlwaysInTime, Find.TickManager.CurTimeSpeed) = old;
                CloseDialogs();
                if (call != null)
                {
                    call.answered = true;
                    if (Find.LetterStack.LettersListForReading.Contains(call)) Find.LetterStack.RemoveLetter(call);
                    Find.Archive.Remove(call);
                    call = null;
                }
                trip?.RecoverPassengers(home);
                band?.Disband();
                if (drawn == null || trip == null) throw new InvalidOperationException("X1 guard option never repainted or retry did not launch");
            });
            Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
            Abroad.TestAlwaysInTime = settings.worldParties = true;
            band = WorldParty.Launch(LWPartyDefOf.LW_WarBand, enemy.Faction, enemy, town);
            settings.maxParties = WorldParty.All.Count + 1;
            call = (ChoiceLetter_CallHome)LetterMaker.MakeLetter(LWLetterDefOf.LW_CallHome);
            call.bandId = band.ID;
            call.townId = town.ID;
            call.ownerId = town.Faction.loadID;
            call.townName = town.Label;
            call.pawn = pawn;
            call.Label = "LW_CallHome_Label".Translate(pawn.Named("PAWN"));
            var tuning = Tuning.T;
            int level = Mathf.Max(pawn.skills?.GetSkill(SkillDefOf.Shooting)?.Level ?? 0, pawn.skills?.GetSkill(SkillDefOf.Melee)?.Level ?? 0);
            float walk = Find.WorldGrid.ApproxDistanceInTiles(home.Tile, town.Tile) * LWPartyDefOf.LW_Envoy.ticksPerTile * 1.3f;
            int storm = Abroad.StormIn(band, town.GetComponent<CompSettlementLife>());
            call.Text = "LW_CallHome_Text".Translate(band.Faction.NameColored.Named("FACTION"), "LW_CallHome_Marching".Translate().Named("STATE"),
                town.Label.Named("TOWN"), pawn.Named("PAWN"), Mathf.RoundToInt(walk).ToStringTicksToPeriod().Named("WALK"),
                Mathf.Max(0, storm).ToStringTicksToPeriod().Named("STORM"),
                Mathf.Min(tuning.callHomeFactorCap, tuning.callHomeFactorPerLevel * level).ToStringPercent().Named("BONUS"));
            call.relatedFaction = band.Faction;
            call.lookTargets = new LookTargets(town);
            Find.LetterStack.ReceiveLetter(call);
            var go = call.Choices.First();
            if (go.disabled) throw new InvalidOperationException("X1 guard disabled at setup");
            call.OpenLetter();
            void AfterDraw()
            {
                if (drawn == null) { nextFrame = AfterDraw; return; }
                // Ordinary traffic can arrive between opening the letter and its first repaint.
                // The colony's own trips are refused at a multiple of the setting (PartyBudget.PlayerCap), so that is filled.
                settings.maxParties = WorldParty.All.Count / PartyBudget.PlayerCapFactor + 1;
                var fill = new List<WorldParty>();
                try
                {
                    while (PartyBudget.RoomForPlayer) fill.Add(WorldParty.Launch(LWPartyDefOf.LW_Visitors, town.Faction, town, home.Parent));
                    if (fill.Count == 0 || WorldParty.All.Count != PartyBudget.PlayerCap(settings.maxParties)) throw new InvalidOperationException("X1 last slot not filled");
                    drawn.action();
                    if (call.answered || !pawn.Spawned || !Find.LetterStack.LettersListForReading.Contains(call))
                        throw new InvalidOperationException("X1 stale choice consumed guard");
                    CloseDialogs();
                    call.OpenLetter();
                    if (!call.Choices.First().disabled) throw new InvalidOperationException("X1 hard stop offered guard");
                }
                finally { foreach (var party in fill) party.Disband(); }
                if (Abroad.CannotGo(call) is string reason) throw new InvalidOperationException("X1 retry blocked " + reason);
                drawn.action();
                trip = WorldParty.All.Single(p => p.Passengers.Contains(pawn));
                if (!call.answered) throw new InvalidOperationException("X1 retry did not close the request");
                Log.Message("[LivingWorld:ui] X1 guard repainted, stale choice refused and retry launched");
            }
            nextFrame = AfterDraw;
        }
    }

    [HarmonyPatch(typeof(DiaOption), nameof(DiaOption.OptOnGUI))]
    private static class AuditGuardRepaint
    {
        private static bool Prepare() => AuditSettings.Prepare();
        private static void Postfix(DiaOption __instance, string ___text)
        {
            if (AuditDepartures.call is { } call && Event.current?.type == EventType.Repaint && !__instance.disabled
                && ___text == "LW_CallHome_Go".Translate(call.pawn.LabelShort).Resolve()) AuditDepartures.drawn = __instance;
        }
    }
}
