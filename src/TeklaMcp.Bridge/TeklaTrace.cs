using System.Collections.Generic;
using System.Diagnostics;

namespace TeklaMcp.Bridge
{
    /// <summary>
    /// Routes System.Diagnostics trace output of Tekla's assemblies into the bridge log.
    /// Tekla's DWG engine calls <c>Trace.Assert(false, message)</c> in its catch blocks. With the default listener that opens a
    /// modal "Assertion Failed" box in this (console) process and blocks the worker thread until someone clicks it, so the
    /// export hangs while Tekla waits ("Creating marks..."). Here no UI is ever shown: failures are logged and collected so
    /// the tool result can report them.
    /// </summary>
    internal sealed class TeklaTrace : TraceListener
    {
        private const int MaxMessageChars = 500;
        private const int MaxKeptFailures = 50;

        private static readonly object Gate = new object();
        private static readonly List<string> Failures = new List<string>();

        /// <summary>Replaces every listener (including DefaultTraceListener and its assert UI). Call once at start-up.</summary>
        public static void Install()
        {
            Trace.Listeners.Clear();
            Trace.Listeners.Add(new TeklaTrace());
            Trace.AutoFlush = true;
        }

        /// <summary>Assertion failures recorded since the last call (oldest first), and clears them.</summary>
        public static List<string> TakeFailures()
        {
            lock (Gate)
            {
                var taken = new List<string>(Failures);
                Failures.Clear();
                return taken;
            }
        }

        public override void Fail(string? message, string? detailMessage)
        {
            string text = Clip((message ?? "") + (string.IsNullOrEmpty(detailMessage) ? "" : " " + detailMessage));
            Log.Info("Tekla assertion failed (no dialog shown): " + text);
            lock (Gate)
            {
                if (Failures.Count < MaxKeptFailures)
                {
                    Failures.Add(text);
                }
            }
        }

        public override void Write(string? message)
        {
            // Partial lines are rare in Tekla's output; log them like full lines.
            WriteLine(message);
        }

        public override void WriteLine(string? message)
        {
            if (!string.IsNullOrWhiteSpace(message))
            {
                Log.Info("[tekla] " + Clip(message!));
            }
        }

        private static string Clip(string text)
        {
            string flat = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
            return flat.Length <= MaxMessageChars ? flat : flat.Substring(0, MaxMessageChars) + "…";
        }
    }
}
