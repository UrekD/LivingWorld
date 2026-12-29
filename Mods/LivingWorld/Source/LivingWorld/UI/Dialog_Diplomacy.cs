using System;
using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>What the colony can ask of a faction, each with its odds and cost; sending closes the dialog.</summary>
    public partial class Dialog_Diplomacy : Window
    {
        private readonly Faction faction;
        private readonly Settlement selectedTown;
        private readonly Func<bool> contextIsCurrent;
        private readonly Game game = Current.Game;
        private readonly int revision = LivingWorldMod.RemovalRevision;
        private Vector2 scroll;

        private struct Option
        {
            public string label, desc, disabled, tip;
            /// <summary>Shown instead of the odds where the answer is not left to chance (with a chance below 0).</summary>
            public string sure;
            public float chance;
            public Action send;
        }

        // Worked out once when the dialog opens (pathfinding and threat points are too costly for every GUI pass).
        private List<Option> options = new();
        private Settlement previewedDestination;
        private int previewedTravel;
        private string cannot, intro, peaceStatus;

        partial void DrawFactionNewsPin(Rect inRect, ref float titleWidth);
        partial void DrawFactionNews(Rect inRect, ref float y);

        public Dialog_Diplomacy(Faction faction)
        {
            this.faction = faction;
            forcePause = true;
            soundAppear = soundClose = null;
            closeOnClickedOutside = true;
            absorbInputAroundWindow = true;
        }

        internal Dialog_Diplomacy(Settlement town) : this(town.Faction)
        {
            selectedTown = town;
            contextIsCurrent = () => town.Faction == faction && town.GetComponent<CompSettlementLife>()?.CanOpenTownDiplomacy == true;
        }

        internal Dialog_Diplomacy(Faction faction, Func<bool> contextIsCurrent) : this(faction)
        {
            this.contextIsCurrent = contextIsCurrent;
        }

        private bool LiveContext() =>
            Current.ProgramState == ProgramState.Playing && game != null && Current.Game == game
            && revision == LivingWorldMod.RemovalRevision && !LivingWorldMod.PreparingForRemoval
            && faction is { def: not null, defeated: false, IsPlayer: false }
            && LivingWorldComponent.Instance is { historyDone: true, preparedForRemoval: false } world
            && world.world == Find.World && Find.World?.factionManager != null && world.FactionById(faction.loadID) == faction
            && (contextIsCurrent?.Invoke() ?? true);

        private void SendGuardedHire(Action send)
        {
            WindowStack stack = Find.WindowStack;
            var existing = new HashSet<Window>(stack.Windows);
            send();
            // HiredBands opens a confirmation synchronously when the price changes. Carry the entry's
            // validity check over to both ways of accepting it and to any subsequent re-quote.
            foreach (Window window in stack.Windows)
            {
                if (existing.Contains(window) || window is not Dialog_MessageBox confirmation) continue;
                Action accept = confirmation.acceptAction;
                if (accept == null || confirmation.buttonAAction != accept) continue;
                confirmation.buttonAAction = confirmation.acceptAction = () =>
                {
                    if (LiveContext() && stack.IsOpen(confirmation) && stack.GetsInput(confirmation)
                        && PlayerDiplomacy.DeskHome() != null) SendGuardedHire(accept);
                };
            }
        }

        public override Vector2 InitialSize => new Vector2(620f, 520f);

        private List<Option> Options(Map home, FactionState state, FactionRelation relation, int? cap)
        {
            var list = new List<Option>();
            int silver = Demands.ColonySilver(home);
            if (relation.kind == FactionRelationKind.Hostile && Diplomacy.Diplomatic(faction))
                AddPeaceOptions(list, home, state, cap, silver);
            AddRisingOptions(list, silver);
            foreach (Faction enemy in PlayerDiplomacy.CallToArmsTargets(faction, preview: true))
            {
                Faction e = enemy;
                list.Add(new Option
                {
                    label = "LW_Dipl_Call".Translate(e.Name), desc = "LW_Dipl_CallDesc".Translate(e.Name), chance = PlayerDiplomacy.CallToArmsChance(faction, e),
                    send = () =>
                    {
                        var enemyState = LivingWorldComponent.Instance.ExistingStateFor(e);
                        if (enemyState?.faction == e && PlayerDiplomacy.PreviewEnemy(faction, enemyState)
                            && PlayerDiplomacy.CallToArmsValid(faction, e))
                            PlayerDiplomacy.Send(faction, EnvoyMission.PlayerCallToArms, enemy: e);
                    },
                });
            }
            if (Feuds.HasOpenFeud(faction))
            {
                int price = Feuds.BloodPrice();
                list.Add(new Option
                {
                    label = "LW_Dipl_Weregild".Translate(price), desc = "LW_Dipl_WeregildDesc".Translate(Feuds.OpenFeudNames(faction)), chance = Feuds.BloodPriceChance(faction),
                    disabled = silver < price ? "LW_Dipl_NotEnoughSilver".Translate().Resolve() : null,
                    send = () => PlayerDiplomacy.Send(faction, EnvoyMission.PlayerWeregild, price),
                });
            }
            if (PlayerDiplomacy.CanDemandTribute(faction))
                list.Add(new Option
                {
                    label = "LW_Dipl_Tribute".Translate(PlayerDiplomacy.TributeAmount(faction)), desc = "LW_Dipl_TributeDesc".Translate(),
                    chance = PlayerDiplomacy.TributeChance(faction), send = () => PlayerDiplomacy.Send(faction, EnvoyMission.PlayerTribute),
                });
            IEnumerable<HireOffer> hires = cap.HasValue
                ? HiredBands.Offers(faction, Math.Min(cap.Value, relation.baseGoodwill), home, cannot)
                : Array.Empty<HireOffer>();
            foreach (HireOffer offer in hires)
            {
                HireOffer o = offer;
                if (o.target == null || o.source == null)
                {
                    // Cannot be made at all (no town of theirs in reach): the reason, with nothing to send.
                    list.Add(new Option { label = "LW_Hire_NoneLabel".Translate(o.enemy?.Name ?? "?"), desc = "LW_Hire_NoneDesc".Translate(), chance = -1f, disabled = o.cannot });
                    continue;
                }
                list.Add(new Option
                {
                    label = "LW_Hire_Option".Translate(o.enemy.Name, Mathf.RoundToInt(o.strength), o.source.Label, o.target.Label, o.price), desc = HiredBands.Describe(o),
                    tip = "LW_Glossary_Tip_Strength",
                    chance = o.acceptChance, disabled = o.cannot ?? (silver < o.price ? "LW_Dipl_NotEnoughSilver".Translate().Resolve() : null),
                    send = () => SendGuardedHire(() => HiredBands.Send(o)),
                });
            }
            int opening = ID;
            for (int i = 0; i < list.Count; i++)
            {
                Option option = list[i];
                Action send = option.send;
                if (send == null) continue;
                bool enabled = cannot == null && option.disabled == null;
                option.send = () =>
                {
                    if (enabled && ID == opening && LiveContext()
                        && Find.WindowStack is WindowStack stack && stack.IsOpen(this) && stack.GetsInput(this)
                        && PlayerDiplomacy.DeskHome() == home) send();
                };
                list[i] = option;
            }
            return list;
        }

        public override void PreOpen()
        {
            base.PreOpen();
            ResetRecentDealings();
            ResetTowns();
            options.Clear();
            intro = peaceStatus = null;
            previewedDestination = null;
            previewedTravel = 0;
            cannot = "LW_Dipl_PreviewUnavailable".Translate();
            if (!LiveContext() || Faction.OfPlayer is not Faction player
                || faction.RelationWith(player, allowNull: true) is not FactionRelation relation
                || LivingWorldComponent.Instance.ExistingStateFor(faction) is not FactionState state || state.faction != faction)
                return;
            Map home = PlayerDiplomacy.DeskHome();
            int? cap = PlayerDiplomacy.PreviewGoodwillCap(faction);
            Settlement dest = previewedDestination = home == null ? null : PlayerDiplomacy.Destination(faction, home, state, preview: true);
            cannot = !PlayerDiplomacy.Enabled ? "LW_Dipl_Off".Translate().Resolve()
                : home == null ? "LW_Dipl_NoColony".Translate().Resolve()
                : !Diplomacy.Diplomatic(faction) ? "LW_Dipl_NoTalk".Translate().Resolve()
                : PlayerDiplomacy.EnvoyBlocker(faction, state) ?? (dest == null ? "LW_Dipl_NoRoute".Translate().Resolve() : null);
            string standing = relation.kind.GetLabelCap() + (cap.HasValue ? " (" + Math.Min(cap.Value, relation.baseGoodwill).ToStringWithSign() + ")" : "");
            if (dest != null)
            {
                int eta = previewedTravel = CaravanArrivalTimeEstimator.EstimatedTicksToArrive(home.Tile, dest.Tile, null);
                intro = relation.kind == FactionRelationKind.Hostile && Diplomacy.Diplomatic(faction)
                    ? "LW_Dipl_PeaceRoute".Translate(home.Parent.Label.Named("PAYER"), dest.Label.Named("TOWN"),
                        eta.ToStringTicksToPeriod().Named("ETA"), standing.Named("RELATION"))
                    : "LW_Dipl_Intro".Translate(dest.Label.Named("TOWN"), eta.ToStringTicksToPeriod().Named("ETA"), standing.Named("RELATION"));
            }
            if (selectedTown != null)
                intro = "LW_TownDiplomacy_SelectedTown".Translate(selectedTown.Label).Resolve() + (intro == null ? "" : "\n" + intro);
            if (home != null) options = Options(home, state, relation, cap);
        }

        public override void DoWindowContents(Rect inRect)
        {
            if (!LiveContext() || (selectedTown != null && previewedDestination != null && previewedDestination.Faction != faction))
            {
                Close(doCloseSound: false);
                return;
            }
            if (dealings is DealingsSnapshot snapshot)
            {
                DrawRecentDealings(inRect, snapshot);
                return;
            }
            if (towns is TownsSnapshot t)
            {
                DrawTowns(inRect, t);
                return;
            }
            Text.Font = GameFont.Medium;
            float titleWidth = inRect.width - 24f;
            DrawFactionNewsPin(inRect, ref titleWidth);
            if (DrawRecentDealingsAction(inRect, ref titleWidth)) return;
            if (DrawTownsAction(inRect, ref titleWidth)) return;
            DrawProfileAction(inRect, ref titleWidth);
            string title = "LW_Dipl_Title".Translate(faction.Name);
            float titleHeight = Text.CalcHeight(title, titleWidth);
            Widgets.Label(new Rect(inRect.x, inRect.y, titleWidth, titleHeight), title);
            if (Widgets.ButtonImage(new Rect(inRect.xMax - 18f, inRect.y, 18f, 18f), TexButton.CloseXSmall, doMouseoverSound: false))
            {
                Close(doCloseSound: false);
                return;
            }
            Text.Font = GameFont.Small;
            float y = inRect.y + Mathf.Max(titleHeight, DealingsActionHeight) + 8f;
            foreach (string line in new[] { intro, peaceStatus, cannot })
            {
                if (line == null) continue;
                float h = Text.CalcHeight(line, inRect.width);
                if (line == cannot) GUI.color = ColorLibrary.RedReadable;
                Widgets.Label(new Rect(inRect.x, y, inRect.width, h), line);
                if (line == intro) TooltipHandler.TipRegion(new Rect(inRect.x, y, inRect.width, h), "LW_Glossary_Tip_Goodwill".Translate());
                GUI.color = Color.white;
                y += h + 10f;
            }
            DrawFactionNews(inRect, ref y);
            if (options.Count == 0)
            {
                Widgets.Label(new Rect(inRect.x, y, inRect.width, 60f), "LW_Dipl_NoOptions".Translate());
                return;
            }
            var outer = new Rect(inRect.x, y, inRect.width, inRect.yMax - y);
            // Each row as tall as its label (Small), description and answer (Tiny) need, all wrapped.
            float descW = outer.width - 16f - 12f - 110f;
            var heights = new List<(float label, float desc, float answer)>();
            float total = 0f;
            foreach (Option o in options)
            {
                Text.Font = GameFont.Small;
                float label = Mathf.Max(22f, Text.CalcHeight(o.label, descW));
                Text.Font = GameFont.Tiny;
                (float label, float desc, float answer) h = (label, Mathf.Max(32f, Text.CalcHeight(o.desc, descW)), Mathf.Max(18f, Text.CalcHeight(Answer(o), descW)));
                heights.Add(h);
                total += h.label + h.desc + h.answer + 20f;
            }
            Text.Font = GameFont.Small;
            var view = new Rect(0f, 0f, outer.width - 16f, total);
            Widgets.BeginScrollView(outer, ref scroll, view);
            y = 0f;
            for (int oi = 0; oi < options.Count; oi++)
            {
                Option o = options[oi];
                (float lh, float dh, float ah) = heights[oi];
                var row = new Rect(0f, y, view.width, lh + dh + ah + 14f);
                Widgets.DrawMenuSection(row);
                Rect inner = row.ContractedBy(6f);
                var name = new Rect(inner.x, inner.y, inner.width - 110f, lh);
                Widgets.Label(name, o.label);
                if (o.tip != null) TooltipHandler.TipRegion(name, o.tip.Translate());
                Text.Font = GameFont.Tiny;
                GUI.color = new Color(0.8f, 0.8f, 0.8f);
                Widgets.Label(new Rect(inner.x, inner.y + lh, inner.width - 110f, dh), o.desc);
                bool sure = o.sure != null && o.disabled == null;
                GUI.color = sure ? new Color(0.5f, 1f, 0.5f) : o.chance < 0f ? new Color(1f, 0.6f, 0.5f) : o.chance >= 0.6f ? new Color(0.5f, 1f, 0.5f) : o.chance >= 0.3f ? Color.white : new Color(1f, 0.6f, 0.5f);
                Widgets.Label(new Rect(inner.x, inner.y + lh + 2f + dh, inner.width - 110f, ah), Answer(o));
                GUI.color = Color.white;
                Text.Font = GameFont.Small;
                var button = new Rect(inner.xMax - 100f, inner.y + 22f, 100f, 30f);
                bool can = cannot == null && o.disabled == null && o.send != null;
                if (!can) GUI.color = new Color(1f, 1f, 1f, 0.4f); // greyed out: cannot send this one now
                bool clicked = Widgets.ButtonText(button, "LW_Dipl_Send".Translate(), doMouseoverSound: false, active: can);
                GUI.color = Color.white;
                if (clicked && can)
                {
                    o.send();
                    Close();
                }
                y += lh + dh + ah + 20f;
            }
            Widgets.EndScrollView();
        }

        /// <summary>The line under an option: what is sure, why it cannot be sent, or the chance.</summary>
        private static string Answer(Option o) =>
            o.sure != null && o.disabled == null ? o.sure : o.chance < 0f ? o.disabled ?? ""
                : ("LW_Dipl_Chance".Translate(o.chance.ToStringPercent()) + (o.disabled != null ? " — " + o.disabled : "")).Resolve();
    }
}
