using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>The one-time orientation letter for a new world: the world is alive, merchants and war bands are
    /// real groups on the map. Sent once, when the world is ready to play, never for a loaded world.</summary>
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
            (tab.TabWindow as MainTabWindow_Chronicle ?? Find.WindowStack.WindowOfType<MainTabWindow_Chronicle>())?.SelectPage<Page_News>();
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
            letter.Text = "LW_FirstRun_LetterText".Translate().Resolve();
            Find.LetterStack.ReceiveLetter(letter);
        }
    }
}