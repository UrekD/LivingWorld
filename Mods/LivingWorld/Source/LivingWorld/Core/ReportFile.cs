using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// The file a player adds to a bug report, written by a button in the mod settings into a folder of the mod's own. Nothing is sent and
    /// nothing is saved in the game. It holds no path, no user name, no save name and no name of a colony or a pawn: log messages contribute only
    /// recognized labels, kinds of errors and names of methods (<see cref="Errors"/>).
    /// </summary>
    internal static class ReportFile
    {
        internal const int MaxErrors = 20, MaxFrames = 10, MaxLetters = 300, MaxCosts = 10;
        internal const string NoName = "<name>";

        private static readonly Regex ErrorKind = new Regex(@"\b(?:[A-Za-z0-9_]+\.)*[A-Za-z0-9_]*Exception\b");
        private static readonly Regex Frame = new Regex(@"^\s*(?:at )?((?:LivingWorld|Verse|RimWorld)[.\w+]+)[.:](\w+)\s*\(");
        private static readonly string[] Areas = { "ruin expedition entry", "ruin expedition chronicle", "mourner", "survivor",
            "tributary", "trade memory", "market receipt", "ruling house", "faiths", "history" };

        internal static string FolderPath => Path.Combine(GenFilePaths.SaveDataFolderPath, "LivingWorld", "Reports");

        /// <summary>The component of the game that is being played; in the main menu the last game's still stands.</summary>
        private static LivingWorldComponent Playing =>
            Current.ProgramState == ProgramState.Playing && LivingWorldComponent.Instance is { } comp && comp.world == Find.World ? comp : null;

        /// <summary>The button: writes the file, says where it is and opens its folder.</summary>
        internal static void WriteAndShow(string folder = null, bool open = true)
        {
            folder ??= FolderPath;
            string path;
            try
            {
                path = Write(folder, Playing);
            }
            catch (Exception e)
            {
                Fail("LW_Report_Failed", "the report could not be written", e);
                return;
            }
            if (open && LegendsExport.CanOpenFolder)
            {
                try
                {
                    Application.OpenURL(folder);
                    MessageLines.Send("LW_Report_Done".Translate().Resolve(), MessageTypeDefOf.TaskCompletion, historical: false);
                    return;
                }
                catch (Exception e)
                {
                    Fail("LW_Report_NotOpened", "the report's folder could not be opened", e);
                }
            }
            Find.WindowStack.Add(new PathWindow(path));
        }

        // Keep the exact file name out of translation, rich text and single-line messages.
        internal sealed class PathWindow : Window
        {
            internal readonly string file;
            private Vector2 scroll;

            internal PathWindow(string path)
            {
                file = path;
                optionalTitle = "LW_Report_Path".Translate().Resolve();
                doCloseButton = forcePause = absorbInputAroundWindow = true;
            }

            public override Vector2 InitialSize => new Vector2(640f, 260f);

            public override void DoWindowContents(Rect inRect)
            {
                inRect.height -= CloseButSize.y + 10f;
                float width = inRect.width - 16f;
                float height = Text.CurTextAreaReadOnlyStyle.CalcHeight(new GUIContent(file), width);
                var view = new Rect(0f, 0f, width, Mathf.Max(inRect.height, height));
                Widgets.BeginScrollView(inRect, ref scroll, view);
                Widgets.TextArea(view, file, readOnly: true);
                Widgets.EndScrollView();
            }
        }

        private static void Fail(string key, string what, Exception e)
        {
            LWLog.Warning($"{what}: {OneLine(e)}");
            MessageLines.Send(key.Translate().Resolve(), MessageTypeDefOf.RejectInput, historical: false);
        }

        private static string OneLine(Exception e) => $"{e.GetType().Name}: {e.Message}".Replace("\r", "").Replace('\n', ' ');

        /// <summary>Writes a new file, never over an older one, and returns its full path.</summary>
        internal static string Write(string folder, LivingWorldComponent comp)
        {
            string text = Build(comp);
            Directory.CreateDirectory(folder);
            string stem = "report_" + DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture);
            for (int n = 1; n <= 100; n++)
            {
                string path = Path.Combine(folder, (n == 1 ? stem : stem + "_" + n) + ".txt");
                if (LegendsExport.TryCreate(path, writer => writer.Write(text), new UTF8Encoding(true))) return Path.GetFullPath(path);
            }
            throw new IOException("no free file name");
        }

        /// <summary>The whole text; <paramref name="comp"/> null: no game is played, the part about the world says so.</summary>
        internal static string Build(LivingWorldComponent comp)
        {
            var names = NamesInGame(comp);
            var text = new StringBuilder();
            text.AppendLine(Label("LW_Report_Title"));
            Part(text, "LW_Report_Versions", Versions);
            Part(text, "LW_Report_Mods", Mods);
            Part(text, "LW_Report_Settings", Settings);
            Part(text, "LW_Report_World", lines => World(lines, comp));
            Part(text, "LW_Report_Hooks", lines => lines.AddRange(HookGuard.All.Where(h => h.repairs > 0).Select(h => h.Name + ": " + h.repairs)));
            Part(text, "LW_Report_Faults", lines => lines.AddRange(LivingWorldComponent.Faults.Select(f => f.Key + ": " + f.Value)));
            Part(text, "LW_Report_Errors", lines => lines.AddRange(Errors(Log.Messages.ToList())));
            return string.Join(Environment.NewLine, text.ToString().Split(Environment.NewLine).Select(line => Clean(line, names)));
        }

        /// <summary>One part under its heading. A part that fails says so and leaves the others whole: a report is wanted most when something is broken.</summary>
        internal static void Part(StringBuilder text, string key, Action<List<string>> fill)
        {
            var lines = new List<string>();
            try
            {
                fill(lines);
            }
            catch (Exception e)
            {
                lines.Add(Label("LW_Report_Unreadable") + ": " + (ExceptionKind(e.GetType().FullName) ?? nameof(Exception)));
                LWLog.Warning($"the part {key} of the report could not be read: {OneLine(e)}");
            }
            if (lines.Count == 0) lines.Add(Label("LW_Report_None"));
            text.AppendLine().Append("== ").Append(Label(key)).AppendLine(" ==");
            foreach (string line in lines) text.AppendLine(line);
        }

        private static string Label(string key) => key.Translate().Resolve();

        private static string Line(string key, object value) => Label(key) + ": " + Convert.ToString(value, CultureInfo.InvariantCulture);

        private static void Versions(List<string> lines)
        {
            lines.Add(Line("LW_Report_Mod", Version(LoadedModManager.GetMod<LivingWorldMod>()?.Content?.ModMetaData?.ModVersion)));
            lines.Add(Line("LW_Report_Game", VersionControl.CurrentVersionStringWithRev));
            List<string> expansions = ModsConfig.ActiveModsInLoadOrder.Where(m => m != null && m.Official && !m.IsCoreMod).Select(Package).ToList();
            lines.Add(Line("LW_Report_Expansions", expansions.Count == 0 ? Label("LW_Report_None") : string.Join(", ", expansions)));
        }

        /// <summary>A release, a candidate, or a test build with its commit (0.16.0-rc10+b57a85ef).</summary>
        internal static string Version(string version) =>
            Regex.IsMatch(version ?? "", @"\A[0-9]+(?:\.[0-9]+){1,3}(?:-rc[0-9]+)?(?:\+[0-9a-f]{7,40})?\z") ? version : "?";

        private static void Mods(List<string> lines)
        {
            foreach (ModMetaData mod in ModsConfig.ActiveModsInLoadOrder)
                if (mod != null) lines.Add(Package(mod));
        }

        // A missing ID can be synthesized from a local author's name and the mod title.
        private static string Package(ModMetaData mod) => mod.HadIncorrectlyFormattedPackageId ? "?" : PackageId(mod.PackageId);

        internal static string PackageId(string id) =>
            Regex.IsMatch(id ?? "", @"\A(?=.{1,66}\z)[a-zA-Z0-9]+(?:\.[a-zA-Z0-9]+)+(?:_steam)?\z") ? id : "?";

        /// <summary>By their names in the settings file, the player's own also in a save that is prepared for removal.</summary>
        private static void Settings(List<string> lines)
        {
            LivingWorldSettings now = LivingWorldMod.Stored, fresh = new LivingWorldSettings();
            foreach (FieldInfo field in typeof(LivingWorldSettings).GetFields(BindingFlags.Instance | BindingFlags.Public))
                if (!Equals(field.GetValue(now), field.GetValue(fresh)))
                    lines.Add($"{field.Name}: {Shown(field, now)} ({Label("LW_Report_Default")}: {Shown(field, fresh)})");
        }

        /// <summary>A choice is stored as a number in a field "xRaw"; the property "x" has its word.</summary>
        private static string Shown(FieldInfo field, LivingWorldSettings settings)
        {
            PropertyInfo choice = field.Name.EndsWith("Raw", StringComparison.Ordinal) ? typeof(LivingWorldSettings).GetProperty(field.Name.Substring(0, field.Name.Length - 3)) : null;
            string value = Convert.ToString(choice == null ? field.GetValue(settings) : choice.GetValue(settings), CultureInfo.InvariantCulture);
            if (field.FieldType == typeof(string) && !string.IsNullOrEmpty(value)
                && (!Regex.IsMatch(value, @"\A[A-Za-z0-9_]+\z") || !Commodities.All.Any(c => c.defName == value))) return "?";
            return string.IsNullOrEmpty(value) ? Label("LW_Report_None") : value;
        }

        private static void World(List<string> lines, LivingWorldComponent comp)
        {
            if (comp == null)
            {
                lines.Add(Label("LW_Report_NoGame"));
                return;
            }
            if (comp.preparedForRemoval) lines.Add(Label("LW_Report_Prepared"));
            lines.Add(Line("LW_Report_WorldAge", WorldDays(comp)));
            lines.Add(Line("LW_Report_ColonyAge", GenDate.DaysPassedSinceSettle));
            lines.Add(Line("LW_Report_Peoples", comp.livingStates.Count(s => s.faction is { defeated: false })));
            lines.Add(Line("LW_Report_Towns", comp.activeSettlements.Count));
            lines.Add(Line("LW_Report_Groups", WorldParty.All.Count));
            lines.Add(Line("LW_Report_Entries", comp.chronicle.Count));
            if (comp.lw_historySkipped != null)
            {
                lines.Add(Label("LW_Report_Partial") + ":");
                lines.AddRange(comp.lw_historySkipped.Select(name => "    " + name));
                if (comp.lw_historySkipped.Count == LivingWorldComponent.MaxSkipped) lines.Add("    …");
            }
            string costs = string.Join(", ", comp.recentDailyMs.Select(ms => ms.ToString("F1", CultureInfo.InvariantCulture)));
            lines.Add(Line("LW_Report_Cost", costs.Length == 0 ? Label("LW_Report_None") : costs));
        }

        /// <summary>The days played and the years of history before them, which only the entry of the landing tells.</summary>
        internal static int WorldDays(LivingWorldComponent comp)
        {
            ChronicleEntry landing = comp.chronicle.entries.FindLast(e => e.defName == "LW_StoryBegins");
            Match years = Regex.Match(landing?.text ?? "", "[0-9]+");
            return GenDate.DaysPassed + (int.TryParse(years.Value, out int past) ? past * GenDate.DaysPerYear : 0);
        }

        /// <summary>Adds a day's cost to the last ones.</summary>
        internal static void KeepCost(List<double> costs, double ms)
        {
            costs.Add(ms);
            if (costs.Count > MaxCosts) costs.RemoveAt(0);
        }

        // A plausible-looking namespace in a log message can itself contain a private name.
        // Emit only symbols we can resolve in the game, this assembly or the runtime.
        private static Type CodeType(string name) =>
            typeof(ReportFile).Assembly.GetType(name) ?? typeof(Pawn).Assembly.GetType(name) ?? typeof(Exception).Assembly.GetType(name);

        private static string ExceptionKind(string name)
        {
            Type type = CodeType(name.Contains('.') ? name : "System." + name);
            return typeof(Exception).IsAssignableFrom(type) ? type.Name : null;
        }

        private static string Method(string row)
        {
            Match match = Frame.Match(row);
            if (!match.Success) return null;
            Type type = CodeType(match.Groups[1].Value);
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
            MethodInfo method = type?.GetMember(match.Groups[2].Value, MemberTypes.Method, flags).OfType<MethodInfo>().FirstOrDefault();
            return method == null || type == typeof(LWLog) ? null : type.FullName + "." + method.Name;
        }

        internal static List<string> Errors(List<LogMessage> log)
        {
            var lines = new List<string>();
            foreach (LogMessage message in log.Where(m => m.type != LogMessageType.Message &&
                         m.text?.IndexOf("LivingWorld", StringComparison.OrdinalIgnoreCase) >= 0).TakeLast(MaxErrors))
            {
                string head = Label("LW_Report_GameError");
                if (message.text.StartsWith("[LivingWorld", StringComparison.Ordinal) || message.text.StartsWith("LivingWorld: ", StringComparison.Ordinal))
                {
                    head = "[LivingWorld]";
                    string area = Areas.FirstOrDefault(a => message.text.StartsWith(head + " " + a, StringComparison.Ordinal));
                    if (area != null) head += " " + area;
                }
                foreach (string kind in ErrorKind.Matches(message.text).Select(m => ExceptionKind(m.Value)).Where(k => k != null).Distinct())
                    head += " / " + kind;
                string repeats = message.repeats > 1 ? $" (x{message.repeats})" : "";
                lines.Add(Label(message.type == LogMessageType.Error ? "LW_Report_Error" : "LW_Report_Warning") + repeats + ": " + head);
                var rows = message.text.Split('\n').Concat(message.StackTrace.Split('\n'));
                lines.AddRange(rows.Select(Method).Where(m => m != null).Distinct().Take(MaxFrames).Select(m => "    at " + m));
            }
            return lines;
        }

        internal static string Clean(string line, List<string> names)
        {
            foreach (string name in NamesOfUser()) line = MaskUser(line, name);
            foreach (string name in names) line = Mask(line, name, RegexOptions.None);
            return line.Length <= MaxLetters ? line : line.Substring(0, MaxLetters) + "…";
        }

        /// <summary>The IDs of our own mods are public and stay, also for a player whose name is their first part.</summary>
        internal static string MaskUser(string line, string name) => Mask(line, name, RegexOptions.IgnoreCase, @"(?!\.(?:livingworld|contacttracing)(?:_steam)?(?![\w.]))");

        private static string Mask(string line, string name, RegexOptions options, string unless = "")
        {
            if (string.IsNullOrWhiteSpace(name) || line.IndexOf(name, StringComparison.OrdinalIgnoreCase) < 0) return line;
            return Regex.Replace(line, @"(?<!\w)" + Regex.Escape(name) + @"(?!\w)" + unless, NoName, options | RegexOptions.CultureInvariant);
        }

        internal static IEnumerable<string> NamesOfUser()
        {
            yield return Environment.UserName;
            yield return Environment.MachineName;
            yield return Path.GetFileName(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
            yield return SteamUtility.SteamPersonaName;
        }

        /// <summary>The names of the saves, and in a running game those of the world, the colony and every pawn the game still knows; the longest first.</summary>
        internal static List<string> NamesInGame(LivingWorldComponent comp)
        {
            var names = new HashSet<string>(GenFilePaths.AllSavedGameFiles.Select(f => Path.GetFileNameWithoutExtension(f.Name)));
            if (comp != null)
            {
                names.Add(Current.Game.Info.permadeathModeUniqueName);
                names.Add(comp.world.info?.name);
                names.Add(Faction.OfPlayerSilentFail?.Name);
                foreach (Settlement s in Find.WorldObjects.Settlements)
                    if (s.Faction is { IsPlayer: true }) names.Add(s.Name);
                foreach (Figure f in comp.figures) names.Add(f.name);
                foreach (Name name in NameUseChecker.AllPawnsNamesEverUsed)
                {
                    names.Add(name.ToStringFull);
                    names.Add(name.ToStringShort);
                    if (name is not NameTriple triple) continue;
                    names.Add(triple.First);
                    names.Add(triple.Last);
                }
            }
            names.RemoveWhere(string.IsNullOrWhiteSpace);
            return names.OrderByDescending(n => n.Length).ToList();
        }
    }
}
