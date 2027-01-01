using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing
{
    public static partial class NewsChecks
    {
        /// <summary>A five-day journey: the silent recap keeps the two most relevant unlettered events elsewhere, and a second caravan
        /// on the same day cannot add another message.</summary>
        private static void CaravanReturn()
        {
            LivingWorldComponent comp = Comp;
            Map map = Find.AnyPlayerHomeMap;
            if (comp == null || map == null || Find.LetterStack == null || Find.Archive == null || Find.UniqueIDsManager == null)
            {
                Expect(false, "caravan return: the loaded colony fixture is incomplete");
                return;
            }

            ChronicleLog live = comp.chronicle;
            var fixture = new ChronicleLog();
            List<Message> liveMessages = AccessTools.StaticFieldRefAccess<List<Message>>(typeof(Messages), "liveMessages");
            List<Message> oldMessages = liveMessages.ToList();
            Action restoreDeliveries = PreserveDeliveries("caravan return");
            int oldDay = comp.lastJourneyNewsDay;
            foreach (Type cache in new[] { typeof(CaravanJourneyNews), typeof(FactionProfile) })
                Expect(!AccessTools.GetDeclaredFields(cache).Any(f => f.IsStatic && (f.FieldType == typeof(Game) || f.FieldType == typeof(LivingWorldComponent))),
                    $"{cache.Name} keeps a strong reference to an earlier game");
            var idManager = Find.UniqueIDsManager;
            FieldInfo[] idFields = AccessTools.GetDeclaredFields(typeof(UniqueIDsManager))
                .Where(f => !f.IsStatic && f.FieldType == typeof(int)).ToArray();
            object[] oldIds = idFields.Select(f => f.GetValue(idManager)).ToArray();
            Caravan shortCaravan = null, first = null, second = null;

            try
            {
                comp.lastJourneyNewsDay = -1;
                string marker = "LW_CaravanJourneyNewsTitle".Translate().Resolve().CapitalizeFirst() + ",";
                foreach (Message old in Find.Archive.ArchivablesListForReading.OfType<Message>()
                    .Where(m => m.text != null && m.text.StartsWith(marker, StringComparison.Ordinal)).ToList())
                    Find.Archive.Remove(old);

                int now = Find.TickManager.TicksGame;
                int start = SimClock.TicksAbs - 5 * GenDate.TicksPerDay;
                ChronicleEntry Add(int id, string def, string text, int tick, bool player = false, PlanetTile? tile = null)
                {
                    var entry = new ChronicleEntry
                    {
                        id = id,
                        defName = def,
                        text = text,
                        ticksAbs = tick,
                        involvesPlayer = player,
                        tile = tile ?? PlanetTile.Invalid,
                    };
                    fixture.entries.Add(entry);
                    return entry;
                }

                ChronicleEntry oldEntry = Add(910001, "LW_WarDeclared", Mark + " before departure", start - 1);
                ChronicleEntry major = Add(910002, "LW_WarDeclared", Mark + " major elsewhere", start + 1);
                ChronicleEntry notable = Add(910003, "LW_LeaderChanged", Mark + " notable elsewhere", start + 2);
                ChronicleEntry lettered = Add(910004, "LW_WarDeclared", Mark + " already lettered", start + 3);
                ChronicleEntry other = Add(910005, "LW_LeaderChanged", Mark + " beyond the cap", start + 4);
                ChronicleEntry fair = Add(910000, "LW_FairPlanned", Mark + " a fair called off", start + 1);
                Expect(fair.ExpiredPreview && fair.def.importance >= ChronicleImportance.Notable, "caravan return: the fair of the fixture is not called off, or too small for the news");
                Add(910006, "LW_LeaderChanged", Mark + " at home", start + 5, player: true, tile: map.Tile);
                Add(910007, "LW_SettlementGrew", Mark + " minor elsewhere", start + 6);
                Add(910008, "LW_WarDeclared", Mark + " after arrival", SimClock.TicksAbs + GenDate.TicksPerDay);
                comp.chronicle = fixture;

                ChoiceLetter letter = LetterMaker.MakeLetter("Caravan return test", lettered.text, LetterDefOf.NeutralEvent);
                Find.LetterStack.LettersListForReading.Add(letter);
                Find.Archive.Add(letter);
                int letterCount = Find.LetterStack.LettersListForReading.Count;
                bool paused = Find.TickManager.Paused;

                Caravan MakeCaravan()
                {
                    var caravan = (Caravan)WorldObjectMaker.MakeWorldObject(WorldObjectDefOf.Caravan);
                    caravan.Tile = map.Tile;
                    caravan.SetFaction(Faction.OfPlayer);
                    Find.WorldObjects.Add(caravan);
                    return caravan;
                }

                shortCaravan = MakeCaravan();
                first = MakeCaravan();
                second = MakeCaravan();
                shortCaravan.creationGameTicks = now - 5 * GenDate.TicksPerDay + 1;
                first.creationGameTicks = now - 5 * GenDate.TicksPerDay;
                second.creationGameTicks = first.creationGameTicks;

                List<Message> beforeArrivals = liveMessages.ToList();
                Patch_CaravanEnterMapUtility_Enter.Prefix(shortCaravan, map);
                Expect(liveMessages.Count == beforeArrivals.Count, "caravan return: a journey shorter than five days produced a message");
                bool prepared = comp.preparedForRemoval;
                try
                {
                    comp.preparedForRemoval = true;
                    Patch_CaravanEnterMapUtility_Enter.Prefix(first, map);
                    Expect(!liveMessages.Except(beforeArrivals).Any(), "caravan return: a prepared save sent news");
                }
                finally { comp.preparedForRemoval = prepared; }
                Patch_CaravanEnterMapUtility_Enter.Prefix(first, map);
                Patch_CaravanEnterMapUtility_Enter.Prefix(second, map);

                List<Message> added = liveMessages.Where(m => !beforeArrivals.Contains(m)).ToList();
                Expect(added.Count == 2, $"caravan return: two arrivals and one short journey produced {added.Count} messages, expected one for each of two events");
                Expect(added.All(m => m.def == MessageTypeDefOf.SilentInput && m.def.sound == null), "caravan return: the recap was not a soundless SilentInput message");
                string text = string.Join("\n", added.Select(m => m.text));
                Expect(text.Contains(major.text) && text.Contains(notable.text), "caravan return: the two most relevant unlettered events are missing");
                Expect(!text.Contains(fair.text), "caravan return: a fair that was called off was named");
                Expect(text.Contains(major.DateString) && text.Contains(notable.DateString), "caravan return: an entry has no date in the recap");
                Expect(!text.Contains(oldEntry.text) && !text.Contains(lettered.text) && !text.Contains(other.text),
                    "caravan return: an event outside the journey, already lettered, or beyond the cap was named");
                Expect(!text.Contains(Mark + " at home") && !text.Contains(Mark + " minor elsewhere") && !text.Contains(Mark + " after arrival"),
                    "caravan return: a home, minor, or future event was named");
                Expect(Find.LetterStack.LettersListForReading.Count == letterCount, "caravan return: the recap sent a letter");
                Expect(Find.TickManager.Paused == paused, "caravan return: the recap changed the pause state");
            }
            finally
            {
                if (shortCaravan != null && !shortCaravan.Destroyed) shortCaravan.Destroy();
                if (first != null && !first.Destroyed) first.Destroy();
                if (second != null && !second.Destroyed) second.Destroy();
                comp.chronicle = live;
                liveMessages.Clear();
                liveMessages.AddRange(oldMessages);
                restoreDeliveries();
                comp.lastJourneyNewsDay = oldDay;
                for (int i = 0; i < idFields.Length; i++) idFields[i].SetValue(idManager, oldIds[i]);
            }
        }
    }
}
