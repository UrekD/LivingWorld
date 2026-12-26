using System.Collections.Generic;
using UnityEngine;
using Verse;

namespace LivingWorld;

/// <summary>In-game glossary of the mod's terms and raw numbers, opened from the settings window.</summary>
public class Dialog_Glossary : Window
{
    // Key pairs resolved once per language below; the heights cache the measurement of the resolved strings.
    private static readonly (string term, string desc)[] Entries =
    {
        ("LW_Glossary_Term_Renown", "LW_Glossary_RenownDesc"),
        ("LW_Glossary_Term_Goodwill", "LW_Glossary_GoodwillDesc"),
        ("LW_Glossary_Term_Unrest", "LW_Glossary_UnrestDesc"),
        ("LW_Glossary_Term_PriceFactor", "LW_Glossary_PriceFactorDesc"),
        ("LW_Glossary_Term_Prosperity", "LW_Glossary_ProsperityDesc"),
        ("LW_Glossary_Term_Strength", "LW_Glossary_StrengthDesc"),
        ("LW_Glossary_Term_NameInTown", "LW_Glossary_NameInTownDesc"),
        ("LW_Glossary_Term_FreeTown", "LW_Glossary_FreeTownDesc"),
        ("LW_Glossary_Term_WarBand", "LW_Glossary_WarBandDesc"),
        ("LW_Glossary_Term_Garrison", "LW_Glossary_GarrisonDesc"),
        ("LW_Glossary_Term_BloodFeud", "LW_Glossary_BloodFeudDesc"),
        ("LW_Glossary_Term_OpenMatters", "LW_Glossary_OpenMattersDesc"),
    };

    private readonly Dictionary<(string text, float width, int font), float> heights = new();
    // Reused across repaints so DoWindowContents allocates nothing per frame beyond the cached measurement.
    private readonly List<float> measured = new();
    // The title, intro and entry strings are language-stable: resolved once per language (the neighbour ChoiceLabel
    // way), so a repaint only measures the cached strings and paints them.
    private static LoadedLanguage textLanguage;
    private static string title, intro;
    private static readonly string[] terms = new string[Entries.Length];
    private static readonly string[] descs = new string[Entries.Length];
    private Vector2 scroll;

    public Dialog_Glossary()
    {
        doCloseX = true;
        closeOnClickedOutside = true;
        absorbInputAroundWindow = true;
        forcePause = true;
        draggable = true;
        soundAppear = soundClose = null;
    }

    public override Vector2 InitialSize => new(580f, Mathf.Min(620f, UI.screenHeight));

    // A measured line height, reused by text and width (the two passes of one repaint measure each line once).
    private float HeightOf(string text, float width, GameFont font)
    {
        var key = (text, width, (int)font);
        if (!heights.TryGetValue(key, out float h)) heights[key] = h = Text.CalcHeight(text, width);
        return h;
    }

    private static void EnsureTexts()
    {
        if (ReferenceEquals(textLanguage, LanguageDatabase.activeLanguage)) return;
        textLanguage = LanguageDatabase.activeLanguage;
        title = "LW_Glossary_Title".Translate().Resolve();
        intro = "LW_Glossary_Intro".Translate().Resolve();
        for (int i = 0; i < Entries.Length; i++)
        {
            terms[i] = Entries[i].term.Translate().Resolve();
            descs[i] = Entries[i].desc.Translate().Resolve();
        }
    }

    public override void DoWindowContents(Rect inRect)
    {
        EnsureTexts();
        Text.Font = GameFont.Medium;
        float titleHeight = HeightOf(title, inRect.width, GameFont.Medium);
        Widgets.Label(new Rect(inRect.x, inRect.y, inRect.width, titleHeight), title);
        Text.Font = GameFont.Small;
        float y = titleHeight + 4f;
        float introHeight = HeightOf(intro, inRect.width, GameFont.Small);
        Widgets.Label(new Rect(inRect.x, inRect.y + y, inRect.width, introHeight), intro);
        y += introHeight + 12f;
        // One pass measures every entry (term Small, description Tiny) so the view height and the rows agree.
        float bodyWidth = inRect.width - 16f;
        measured.Clear();
        float total = 0f;
        for (int i = 0; i < Entries.Length; i++)
        {
            Text.Font = GameFont.Small;
            float termHeight = HeightOf(terms[i], bodyWidth, GameFont.Small);
            Text.Font = GameFont.Tiny;
            float descHeight = HeightOf(descs[i], bodyWidth, GameFont.Tiny);
            measured.Add(termHeight);
            measured.Add(descHeight);
            total += termHeight + descHeight + 14f;
        }
        var view = new Rect(0f, 0f, bodyWidth, total);
        Widgets.BeginScrollView(new Rect(inRect.x, inRect.y + y, inRect.width, inRect.yMax - inRect.y - y), ref scroll, view);
        float rowY = 0f;
        for (int i = 0; i < Entries.Length; i++)
        {
            float termHeight = measured[i * 2];
            float descHeight = measured[i * 2 + 1];
            Text.Font = GameFont.Small;
            Widgets.Label(new Rect(0f, rowY, bodyWidth, termHeight), terms[i]);
            Text.Font = GameFont.Tiny;
            GUI.color = new Color(0.8f, 0.8f, 0.8f);
            Widgets.Label(new Rect(0f, rowY + termHeight, bodyWidth, descHeight), descs[i]);
            GUI.color = Color.white;
            rowY += termHeight + descHeight + 14f;
        }
        Widgets.EndScrollView();
    }
}