using System;
using System.IO;
using System.Text.Json;
using TeklaMcp.Core.Protocol;

namespace TeklaMcp.Core.Engine
{
    /// <summary>
    /// A registry value the bridge wrote for one export (GrpcServerPort). Kept in a small file while it is in place, so a
    /// bridge that is killed mid-export can be cleaned up by the next one.
    /// </summary>
    public sealed class PortJournalEntry
    {
        public string Session { get; set; } = "";
        public int Written { get; set; }
        public int Previous { get; set; }
        public int BridgeProcessId { get; set; }
        public DateTime WrittenUtc { get; set; }
    }

    /// <summary>The drawing Tekla's DWG engine has opened in the background for the export that is running now.</summary>
    public sealed class EngineDrawingMark
    {
        public string DrawingId { get; set; } = "";
        public string Mark { get; set; } = "";
        public int BridgeProcessId { get; set; }
        public DateTime OpenedUtc { get; set; }
    }

    public enum OpenDrawingOrigin
    {
        /// <summary>No record: the drawing may be the user's.</summary>
        Unknown,

        /// <summary>Opened by this tool's export, whose bridge is gone: left behind by an interrupted export.</summary>
        LeftByInterruptedExport,

        /// <summary>Opened by an export that is still running in another bridge.</summary>
        ExportRunning,
    }

    /// <summary>Small JSON state files under %LOCALAPPDATA%\TeklaMcp (one writer at a time: the bridge worker thread).</summary>
    public static class EngineState
    {
        public const string PortJournalFile = "presentation-port.json";
        public const string DrawingMarkFile = "engine-open-drawing.json";

        public static string DefaultPath(string fileName) =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TeklaMcp", fileName);

        public static void Write<T>(string path, T value)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string temp = path + "." + System.Diagnostics.Process.GetCurrentProcess().Id + ".tmp"; // two bridges never share a temp file
            File.WriteAllText(temp, JsonSerializer.Serialize(value, Json.Options));
            if (File.Exists(path))
            {
                File.Replace(temp, path, null);
            }
            else
            {
                File.Move(temp, path);
            }
        }

        /// <summary>The stored value, or null when the file is missing or unreadable.</summary>
        public static T? TryRead<T>(string path) where T : class
        {
            try
            {
                return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), Json.Options) : null;
            }
            catch (Exception ex) when (ex is IOException || ex is JsonException || ex is UnauthorizedAccessException)
            {
                return null;
            }
        }

        /// <summary>Removes the tool's own state file (never anything else).</summary>
        public static void Clear(string path)
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }

        /// <summary>Who opened the drawing that is open in Tekla now, judged from the engine's mark.</summary>
        public static OpenDrawingOrigin Classify(EngineDrawingMark? mark, string? openDrawingId, bool markOwnerAlive)
        {
            if (mark == null || string.IsNullOrEmpty(openDrawingId) ||
                !string.Equals(mark.DrawingId, openDrawingId, StringComparison.OrdinalIgnoreCase))
            {
                return OpenDrawingOrigin.Unknown;
            }

            return markOwnerAlive ? OpenDrawingOrigin.ExportRunning : OpenDrawingOrigin.LeftByInterruptedExport;
        }
    }
}
