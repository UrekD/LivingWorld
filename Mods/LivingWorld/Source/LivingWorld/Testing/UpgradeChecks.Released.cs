using System;
using System.Linq;
using System.Xml.Linq;
using RimWorld;
using Verse;

namespace LivingWorld.Testing;

internal static partial class UpgradeChecks
{
    // Stage actions only after all the read-only, paused-load comparisons.
    private static Action releasedAction;

    private static void ReleasedCase(string name, Action run)
    {
        releasedAction = () =>
        {
            int before = problems.Count;
            try
            {
                run();
                Case(name, problems.Count == before, "paused load and settlement");
            }
            catch (Exception e) { Fail(name, e.ToString()); }
        };
    }

    private static void Captives(XElement component)
    {
        XElement held = component.Element("prisoners").Elements("li").Single(x => (string)x.Element("lw_kind") == "Warlord");
        XElement taken = component.Element("lw_taken").Elements("li").Single(x => (string)x.Element("told") == "Price");
        LivingWorldComponent comp = LivingWorldComponent.Instance;
        PrisonerRecord warlord = comp.prisoners.Single(x => x.pawn.GetUniqueLoadID() == (string)held.Element("pawn"));
        TakenRecord r = comp.lw_taken.Single(x => x.pawn.GetUniqueLoadID() == (string)taken.Element("pawn"));
        Pawn pawn = r.pawn;
        Faction captor = comp.FactionById((int)taken.Element("faction"));
        int price = (int)taken.Element("price"), since = (int)taken.Element("since");
        bool Terms() => Taken.Of(pawn) == r && r.told == TakenTold.Price && r.factionId == captor.loadID
            && captor.kidnapped.KidnappedPawnsListForReading.Contains(pawn) && r.townId == (int)taken.Element("town")
            && r.townName == (string)taken.Element("townName") && r.price == price && price > 0
            && r.end == (int)taken.Element("end") && r.end > Find.TickManager.TicksGame && r.sinceTick == since;
        bool Rank() => warlord.lw_kind == HostageKind.Warlord && warlord.pawn.ageTracker.AgeBiologicalYears == 17
            && Hostages.InCustody(warlord) && Hostages.CountingFor(comp.FactionById((int)held.Element("faction"))) == warlord;
        Case("captives-load", Rank() && Terms(), $"warlord {warlord.lw_kind}, {r.townName} asks {r.price} until {r.end}");
        Prisoners.DailyCheck(comp);
        Taken.DailyCheck(comp);
        Case("custody", Rank() && Terms(), "both claims after daily check");
        var letter = Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_TakenRansom>().Single(l => l.captive == pawn && l.since == since);
        DiaOption pay = letter.Choices.First();
        var home = Neighbourhood.Home;
        int coins = Demands.ColonySilver(home);
        float treasury = comp.StateFor(captor).treasury;
        var row = OpenMatters.Build(Find.TickManager.TicksGame).Single(m => m.kind == MatterKind.Taken && m.sortId == pawn.thingIDNumber);
        if (coins < 2 * price || pay.disabled || row.act == null) throw new InvalidOperationException("need two ransoms and both payment routes");
        row.act();
        Dialog_MessageBox box = Find.WindowStack.Windows.OfType<Dialog_MessageBox>().Last();
        try
        {
            Case("ransom-confirm", Terms() && Demands.ColonySilver(home) == coins, "no early payment");
            box.buttonAAction();
        }
        finally { box.Close(doCloseSound: false); }
        bool PaidOnce() => pawn.SpawnedOrAnyParentSpawned && pawn.MapHeld == home && !pawn.Dead && pawn.Faction == Faction.OfPlayer
            && Taken.Of(pawn) == null && !PawnUtility.IsKidnappedPawn(pawn) && Demands.ColonySilver(home) == coins - price
            && Math.Abs(comp.StateFor(captor).treasury - treasury - price) < 0.5f;
        Case("ransom-region", PaidOnce(), $"expected one debit of {price}");
        pay.action();
        Case("ransom-revisit", letter.Choices.Count() == 1 && Taken.TryPay(pawn, since) == OfferResult.Moot && PaidOnce(),
            "old letter cannot collect again");
    }
}
