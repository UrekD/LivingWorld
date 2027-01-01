using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>The Why? of a chronicle row or a war card: the telling, then its facts one a line (specs/v22.md, part A). The same answer a letter shows in its own dialog.</summary>
    public class Dialog_Why : Window
    {
        public const float ButtonWidth = 54f;
        private readonly string title, answer;
        private Vector2 scroll;

        public override Vector2 InitialSize => new(560f, Mathf.Min(360f, UI.screenHeight));

        private Dialog_Why(string title, string answer)
        {
            this.title = title;
            this.answer = answer;
            doCloseX = true;
            doCloseButton = true;
            closeOnClickedOutside = true;
            absorbInputAroundWindow = false;
        }

        /// <summary>Opens the answer for the entry; nothing when the entry has none.</summary>
        public static void Open(ChronicleEntry e)
        {
            if (Why.Answer(e) is string answer)
                Find.WindowStack.Add(new Dialog_Why(Head(e), answer));
        }

        /// <summary>The telling above its reasons. A declared war without the cause in brackets: the lines below say it in full. An old one that has no lines keeps it.</summary>
        internal static string Head(ChronicleEntry e)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            return e.def == LWChronicleDefOf.LW_WarDeclared && Why.Has(e.id) && comp.FactionById(e.factionA) is { } a && comp.FactionById(e.factionB) is { } b
                ? "LW_Why_HeadWar".Translate(a.Name.Named("A"), b.Name.Named("B")).Resolve() : Roots.Display(e);
        }

        /// <summary>The one button of the feature: drawn only when the entry has an answer; true when it was drawn (callers make room for it).</summary>
        public static bool Button(Rect rect, ChronicleEntry e)
        {
            if (!Why.HasAnswer(e)) return false;
            if (Widgets.ButtonText(rect, "LW_Why_Button".Translate(), doMouseoverSound: false)) Open(e);
            TooltipHandler.TipRegion(rect, "LW_Why_ButtonTip".Translate());
            return true;
        }

        public override void DoWindowContents(Rect inRect)
        {
            Text.Font = GameFont.Medium;
            Widgets.Label(new Rect(inRect.x, inRect.y, inRect.width, 32f), "LW_Why_Title".Translate());
            Text.Font = GameFont.Small;
            float y = inRect.y + 36f;
            GUI.color = Color.gray;
            float titleHeight = Text.CalcHeight(title, inRect.width);
            Widgets.Label(new Rect(inRect.x, y, inRect.width, titleHeight), title);
            GUI.color = Color.white;
            y += titleHeight + 8f;
            var list = new Rect(inRect.x, y, inRect.width, inRect.yMax - y - CloseButSize.y - 8f);
            float width = list.width - 16f;
            var view = new Rect(0f, 0f, width, Text.CalcHeight(answer, width));
            Widgets.BeginScrollView(list, ref scroll, view);
            Widgets.Label(view, answer);
            Widgets.EndScrollView();
        }
    }

    /// <summary>
    /// Letters: a telling that has an answer gets a Why? choice beside Close and the jump. The letter is the game's own
    /// (a StandardLetter); the link from its ID to the entry lives in our component, so without the mod the letter is as before.
    /// </summary>
    [HarmonyPatch(typeof(StandardLetter), nameof(StandardLetter.Choices), MethodType.Getter)]
    internal static class Patch_StandardLetter_Choices_Why
    {
        private static void Postfix(StandardLetter __instance, bool __runOriginal, ref IEnumerable<DiaOption> __result)
        {
            if (!__runOriginal || __result == null || __instance == null) return;
            try
            {
                if (Option(__instance) is not DiaOption why) return;
                // The game's letter begins with Close; with an answer to read it goes to the end, below Why?.
                List<DiaOption> options = __result.ToList();
                int close = options.FindIndex(o => IsClose(o));
                options.Add(why);
                if (close >= 0) { options.Add(options[close]); options.RemoveAt(close); }
                __result = options;
            }
            catch (System.Exception e) { LWLog.ErrorOnce("why choice: " + e, 0x4c570f21); }
        }

        private static readonly AccessTools.FieldRef<DiaOption, string> TextOf = AccessTools.FieldRefAccess<DiaOption, string>("text");

        private static bool IsClose(DiaOption o) => o != null && TextOf(o) == "Close".Translate().Resolve();

        internal static DiaOption Option(StandardLetter letter)
        {
            if (Why.Answer(letter) is string answer) return new DiaOption("LW_Why_Button".Translate()) { link = Node(letter, answer) };
            if (Why.DigestEntries(letter) is not { Count: > 0 } wars) return null;
            // World news: each war under its own name; more than one behind a single choice, so the letter does not fill with buttons.
            if (wars.Count == 1) return War(letter, wars[0]);
            DiaNode list = Node(letter, "LW_Why_WhichWar".Translate());
            list.options.InsertRange(0, wars.Select(e => War(letter, e)));
            return new DiaOption("LW_Why_Button".Translate()) { link = list };
        }

        private static DiaOption War(StandardLetter letter, ChronicleEntry e) =>
            new DiaOption("LW_Why_War".Translate(Name(e.factionA).Named("A"), Name(e.factionB).Named("B"))) { link = Node(letter, Why.Answer(e)) };

        private static string Name(int factionId) => LivingWorldComponent.Instance.FactionById(factionId)?.Name ?? "LW_Why_GonePeople".Translate().Resolve();

        private static DiaNode Node(StandardLetter letter, TaggedString text)
        {
            var node = new DiaNode(text);
            var back = new DiaOption("LW_Why_Back".Translate()) { resolveTree = true };
            back.action = () => { if (Find.LetterStack.LettersListForReading.Contains(letter) || Find.Archive.Contains(letter)) letter.OpenLetter(); };
            node.options.Add(back);
            // As the letter's own Close: the letter is read and goes.
            node.options.Add(new DiaOption("Close".Translate()) { resolveTree = true, action = () => Find.LetterStack.RemoveLetter(letter) });
            return node;
        }
    }
}
