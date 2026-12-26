using System.Collections.Generic;
using System.Linq;
using System.Text;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>The one-time orientation letter for a new world: the world is alive, merchants and war bands are
    /// real groups on the map, and these are the towns nearest to the colony. Sent once, when the world is ready to play, never for a loaded world.</summary>
    public class ChoiceLetter_FirstRun : ChoiceLetter
    {
        /// <summary>The letter sits in the stack for the player to open; it must not pop a dialog over the landing.</summary>
        public override bool ShouldAutomaticallyOpenLetter => false;

        public override IEnumerable<DiaOption> Choices
        {
            get
            {
                yield return new DiaOption("LW_FirstRun_OpenChronicle".Translate()) { action = OpenChronicle, resolveTree = true };
                yield return new DiaOption("LW_FirstRun_OpenWorldMap".Translate()) { action = OpenWorldMap, resolveTree = true };
                yield return Option_Close;
            }
        }

        private static void OpenChronicle()
        {
            MainButtonDef tab = DefDatabase<MainButtonDef>.GetNamed("LW_Chronicle", false);
            if (tab == null) return;
            Find.MainTabsRoot.SetCurrentTab(tab, playSound: false);
            (tab.TabWindow as MainTabWindow_Chronicle ?? Find.WindowStack.WindowOfType<MainTabWindow_Chronicle>())?.SelectPage<Page_Region>();
        }

        private static void OpenWorldMap()
        {
            CameraJumper.TryShowWorld();
            Find.WindowStack.Add(new FloatMenu(WorldOverlay.MenuOptions()));
        }

        /// <summary>Sends the letter once per world, only for a world born this session and never while a history runs.</summary>
        internal static void SendOnce(LivingWorldComponent comp)
        {
            if (comp.firstRunLetterSent || WorldHistory.Running || !comp.bornNew) return;
            comp.firstRunLetterSent = true;
            // Back on the new-game pages and another world: the game and its letters are the same one, the world is new.
            if (Find.LetterStack.LettersListForReading.Exists(l => l is ChoiceLetter_FirstRun)) return;
            Testing.FirstRunChecks.OnLetterSend();
            var letter = (ChoiceLetter_FirstRun)LetterMaker.MakeLetter(LWLetterDefOf.LW_FirstRun);
            letter.Label = "LW_FirstRun_LetterLabel".Translate().Resolve();
            letter.Text = Body();
            Find.LetterStack.ReceiveLetter(letter);
        }

        /// <summary>The colony has its map. A letter written while the history ran on the site page knew no place yet; it learns it now.</summary>
        internal static void Notify_Landed()
        {
            foreach (Letter l in Find.LetterStack.LettersListForReading)
                if (l is ChoiceLetter_FirstRun letter) letter.Text = Body();
        }

        private static string Body() => "LW_FirstRun_LetterText".Translate(NearTowns(Neighbourhood.Home).Named("NEAR")).Resolve();

        /// <summary>The three towns nearest to the colony, how far they are, whose they are and how those stand to it; empty before the landing.</summary>
        private static string NearTowns(Map home)
        {
            if (home == null) return "";
            List<Settlement> towns = Find.WorldObjects.Settlements
                .Where(t => CompSettlementLife.IsSimulatable(t) && !float.IsInfinity(Page_Settlements.Distance(home, t)))
                .OrderBy(t => Page_Settlements.Distance(home, t)).ThenBy(t => t.ID).Take(3).ToList();
            if (towns.Count == 0) return "";
            var sb = new StringBuilder("LW_FirstRun_Near".Translate().Resolve());
            foreach (Settlement t in towns)
            {
                string standing = t.Faction.HostileTo(Faction.OfPlayer) ? "LW_FirstRun_Enemies"
                    : t.Faction.PlayerRelationKind == FactionRelationKind.Ally ? "LW_FirstRun_Friends" : "LW_FirstRun_Neither";
                sb.Append("LW_FirstRun_Town".Translate(t.Label.Named("TOWN"), CountLabel.Of("LW_FirstRun_Tiles", Mathf.RoundToInt(Page_Settlements.Distance(home, t))).Named("DISTANCE"),
                    t.Faction.Name.Named("FACTION"), standing.Translate().Resolve().Named("STANDING")).Resolve());
            }
            return sb.ToString();
        }
    }
}