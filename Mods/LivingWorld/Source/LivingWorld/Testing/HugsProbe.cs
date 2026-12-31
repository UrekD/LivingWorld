using System;
using System.Collections;
using System.Reflection;
using System.Text;
using HarmonyLib;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>
    /// Diagnostic probe for the v0.4 s13 HugsLib failure (diagnosis only, plans diplomacy and load): logs every
    /// <see cref="LongEventHandler.QueueLongEvent"/> call with its caller stack, and dumps the pending
    /// long-event state on demand. Test code; never active in other plans.
    /// </summary>
    public static class HugsProbe
    {
        [HarmonyPatch(typeof(LongEventHandler), nameof(LongEventHandler.QueueLongEvent), typeof(Action), typeof(string),
            typeof(bool), typeof(Action<Exception>), typeof(bool), typeof(bool), typeof(Action))]
        private static class QueueLog
        {
            private static bool Prepare() => GenCommandLine.TryGetCommandLineArg("livingworld-plan", out string plan) && (plan == "diplomacy" || plan == "load");

            private static void Postfix(Action action, string textKey, bool doAsynchronously)
            {
                var stack = new System.Diagnostics.StackTrace(1, false);
                var sb = new StringBuilder($"[LW-PROBE] queued '{textKey ?? "(null)"}' async={doAsynchronously} from:");
                int shown = 0;
                for (int i = 0; i < stack.FrameCount && shown < 8; i++)
                {
                    MethodBase m = stack.GetFrame(i)?.GetMethod();
                    if (m == null || m.DeclaringType == typeof(LongEventHandler)) continue;
                    sb.Append("\n  ").Append(m.DeclaringType?.Name).Append('.').Append(m.Name);
                    shown++;
                }
                LWLog.Message(sb.ToString());
            }
        }

        /// <summary>The pending long-event state: the current event and the whole queue, described by reflection.</summary>
        public static string Dump(string where)
        {
            const BindingFlags F = BindingFlags.NonPublic | BindingFlags.Static;
            Type t = typeof(LongEventHandler);
            StringBuilder sb = new StringBuilder($"[LW-PROBE] {where}: AnyEventNowOrWaiting={LongEventHandler.AnyEventNowOrWaiting}");
            object cur = t.GetField("currentEvent", F)?.GetValue(null);
            sb.Append(" current=").Append(Describe(cur));
            IEnumerable q = t.GetField("eventQueue", F)?.GetValue(null) as IEnumerable;
            int n = 0;
            if (q != null)
                foreach (object e in q)
                {
                    sb.Append(" queue[").Append(n++).Append("]=").Append(Describe(e));
                }
            if (n == 0) sb.Append(" queue=empty");
            return sb.ToString();
        }

        internal static string Describe(object e)
        {
            if (e == null) return "null";
            Type ty = e.GetType();
            string text = ty.GetField("eventText")?.GetValue(e) as string;
            object async = ty.GetField("doAsynchronously")?.GetValue(e);
            object shown = ty.GetField("alreadyDisplayed")?.GetValue(e);
            object useStd = ty.GetProperty("UseStandardWindow")?.GetValue(e);
            object wait = ty.GetProperty("ShouldWaitUntilDisplayed")?.GetValue(e);
            string action = "";
            if (ty.GetField("eventAction")?.GetValue(e) is Delegate act && act.Method != null)
                action = act.Method.DeclaringType?.FullName + "." + act.Method.Name;
            return $"{{text='{text}', async={async}, displayed={shown}, useStdWin={useStd}, waitUntilShown={wait}, action={action}}}";
        }
    }
}