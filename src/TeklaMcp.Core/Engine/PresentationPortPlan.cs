using System;
using System.Collections.Generic;
using System.Linq;

namespace TeklaMcp.Core.Engine
{
    /// <summary>A GrpcServerPort value found under Drawings\PresentationPlugin\&lt;session&gt;.</summary>
    public sealed class PublishedPort
    {
        public PublishedPort(string session, int port)
        {
            Session = session;
            Port = port;
        }

        public string Session { get; }

        public int Port { get; }
    }

    /// <summary>
    /// Tekla's presentation client reads the port from Drawings\PresentationPlugin\&lt;SESSIONNAME or "Default"&gt;. Tekla writes it
    /// under its own session name (e.g. "Console" when started from the desktop), while a bridge started from another
    /// process often has no SESSIONNAME and reads "Default". This decides which published values are worth trying.
    /// </summary>
    public static class PresentationPortPlan
    {
        public const string DefaultSession = "Default";

        /// <summary>The session key Tekla's client reads for a given SESSIONNAME value.</summary>
        public static string ReaderSession(string? sessionName) =>
            string.IsNullOrEmpty(sessionName) ? DefaultSession : sessionName!;

        /// <summary>
        /// Published ports the running Tekla actually listens on, excluding the reader's own session (already tried) and
        /// duplicate ports; "Console" first, then by session name.
        /// </summary>
        public static IReadOnlyList<PublishedPort> Candidates(IEnumerable<PublishedPort> published, ICollection<int> listening, string readerSession)
        {
            var seen = new HashSet<int>();
            return published
                .Where(p => p.Port > 0 && listening.Contains(p.Port))
                .Where(p => !string.Equals(p.Session, readerSession, StringComparison.OrdinalIgnoreCase))
                .OrderBy(p => string.Equals(p.Session, "Console", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenBy(p => p.Session, StringComparer.OrdinalIgnoreCase)
                .Where(p => seen.Add(p.Port))
                .ToList();
        }
    }
}
