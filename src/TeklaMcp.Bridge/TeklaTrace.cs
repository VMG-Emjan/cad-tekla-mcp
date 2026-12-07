using System.Collections.Generic;
using System.Diagnostics;
using TeklaMcp.Core.Engine;

namespace TeklaMcp.Bridge
{
    /// <summary>
    /// Routes System.Diagnostics trace output of Tekla's assemblies into the bridge log, never as UI: Tekla's DWG engine calls
    /// Trace.Assert(false, message) in its catch blocks, which with the default listener opens a modal box in this console
    /// process and blocks the worker thread. See <see cref="TraceCollector"/>.
    /// </summary>
    internal static class TeklaTrace
    {
        private static readonly TraceCollector Collector = new TraceCollector(Log.Info);

        /// <summary>Replaces every listener (including DefaultTraceListener and its assert UI). Call once at start-up.</summary>
        public static void Install()
        {
            Trace.Listeners.Clear();
            Trace.Listeners.Add(Collector);
            Trace.AutoFlush = true;
        }

        /// <summary>Assertion failures recorded since the last call (oldest first), and clears them.</summary>
        public static List<string> TakeFailures() => Collector.TakeFailures();
    }
}
