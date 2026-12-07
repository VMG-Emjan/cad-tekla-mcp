using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace TeklaMcp.Core.Engine
{
    /// <summary>
    /// Counts exceptions thrown inside Tekla's DWG engine while it converts one drawing. The engine swallows them per object,
    /// so a file can be written with parts missing; the count turns that into a warning.
    /// </summary>
    public sealed class EngineErrorTally
    {
        public const string EngineNamespace = "DrawingExport";

        private readonly Dictionary<string, int> _byType = new Dictionary<string, int>(StringComparer.Ordinal);

        public int Count { get; private set; }

        /// <summary>Records an exception if it was thrown by engine code; known harmless ones are ignored.</summary>
        public void Add(string typeName, string? sourceNamespace, string? message)
        {
            if (sourceNamespace == null || !sourceNamespace.StartsWith(EngineNamespace, StringComparison.Ordinal))
            {
                return;
            }

            // .NET probes for generated XmlSerializers assemblies and falls back silently.
            if (typeName.EndsWith("FileNotFoundException", StringComparison.Ordinal) &&
                (message ?? "").IndexOf(".XmlSerializers", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return;
            }

            _byType.TryGetValue(typeName, out int n);
            _byType[typeName] = n + 1;
            Count++;
        }

        /// <summary>"NullReferenceException ×3, InvalidOperationException ×1", or null when nothing was counted.</summary>
        public string? Summary() => Count == 0
            ? null
            : string.Join(", ", _byType.OrderByDescending(p => p.Value).ThenBy(p => p.Key)
                .Select(p => ShortName(p.Key) + " ×" + p.Value));

        private static string ShortName(string typeName)
        {
            int dot = typeName.LastIndexOf('.');
            return dot >= 0 ? typeName.Substring(dot + 1) : typeName;
        }
    }

    /// <summary>
    /// Trace listener that never shows UI. Tekla's DWG engine calls Trace.Assert(false, message) in its catch blocks; the
    /// default listener turns that into a modal "Assertion Failed" box which blocks the calling thread. Here failures are
    /// logged and kept so the tool result can report them.
    /// </summary>
    public sealed class TraceCollector : TraceListener
    {
        public const int MaxMessageChars = 500;
        public const int MaxKeptFailures = 50;

        private readonly Action<string> _log;
        private readonly object _gate = new object();
        private readonly List<string> _failures = new List<string>();

        public TraceCollector(Action<string> log) => _log = log;

        /// <summary>Failures recorded since the last call (oldest first); clears them.</summary>
        public List<string> TakeFailures()
        {
            lock (_gate)
            {
                var taken = new List<string>(_failures);
                _failures.Clear();
                return taken;
            }
        }

        public override void Fail(string? message, string? detailMessage)
        {
            string text = Clip((message ?? "") + (string.IsNullOrEmpty(detailMessage) ? "" : " " + detailMessage));
            _log("Tekla assertion failed (no dialog shown): " + text);
            lock (_gate)
            {
                if (_failures.Count < MaxKeptFailures)
                {
                    _failures.Add(text);
                }
            }
        }

        public override void Write(string? message) => WriteLine(message);

        public override void WriteLine(string? message)
        {
            if (!string.IsNullOrWhiteSpace(message))
            {
                _log("[tekla] " + Clip(message!));
            }
        }

        internal static string Clip(string text)
        {
            string flat = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
            return flat.Length <= MaxMessageChars ? flat : flat.Substring(0, MaxMessageChars) + "…";
        }
    }
}
