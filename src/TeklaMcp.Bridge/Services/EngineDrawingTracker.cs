using System;
using System.Diagnostics;
using System.IO;
using Tekla.Structures.Drawing;
using TeklaMcp.Core.Drawings;
using TeklaMcp.Core.Engine;

namespace TeklaMcp.Bridge.Services
{
    /// <summary>
    /// Remembers which drawing Tekla's DWG engine has opened in the background, in a small file, so that after an interrupted
    /// export (bridge killed, session stopped) the drawing left open in Tekla can be told apart from one the user opened.
    /// The tool still never closes it: it only says whose it is.
    /// </summary>
    internal static class EngineDrawingTracker
    {
        private static readonly string MarkPath = EngineState.DefaultPath(EngineState.DrawingMarkFile);

        public static void Opening(string drawingId, string mark)
        {
            try
            {
                EngineState.Write(MarkPath, new EngineDrawingMark
                {
                    DrawingId = drawingId,
                    Mark = mark,
                    BridgeProcessId = Process.GetCurrentProcess().Id,
                    OpenedUtc = DateTime.UtcNow,
                });
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                Log.Info("Could not record the engine's open drawing: " + ex.Message);
            }
        }

        public static void Closed()
        {
            try
            {
                EngineState.Clear(MarkPath);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                Log.Info("Could not clear the engine's open-drawing record: " + ex.Message);
            }
        }

        /// <summary>Whose the open drawing is. With no drawing open, a stale record of a dead bridge is removed.</summary>
        public static OpenDrawingOrigin OriginOf(Drawing? open)
        {
            EngineDrawingMark? mark = EngineState.TryRead<EngineDrawingMark>(MarkPath);
            if (mark == null)
            {
                return OpenDrawingOrigin.Unknown;
            }

            // This bridge is answering a call, so it is not exporting: its own record counts as left behind.
            bool ownerAlive = mark.BridgeProcessId != Process.GetCurrentProcess().Id && IsAlive(mark.BridgeProcessId);
            if (open == null)
            {
                if (!ownerAlive)
                {
                    Closed();
                }

                return OpenDrawingOrigin.Unknown;
            }

            return EngineState.Classify(mark, DrawingService.IdOf(open), ownerAlive);
        }

        /// <summary>Sentence for messages about an open drawing, or null when its origin is unknown.</summary>
        public static string? Note(Drawing open)
        {
            switch (OriginOf(open))
            {
                case OpenDrawingOrigin.LeftByInterruptedExport:
                    return "Drawing " + Wildcard.StripBrackets(open.Mark) + " was most likely left open in the background by an interrupted " +
                           "DWG export of this tool. If no one has edited it since, close it in Tekla without saving, then retry.";
                case OpenDrawingOrigin.ExportRunning:
                    return "Drawing " + Wildcard.StripBrackets(open.Mark) + " is being exported right now by another Tekla MCP session; " +
                           "wait until it has finished.";
                default:
                    return null;
            }
        }

        internal static bool IsAlive(int processId)
        {
            try
            {
                using (Process p = Process.GetProcessById(processId))
                {
                    return !p.HasExited;
                }
            }
            catch (ArgumentException)
            {
                return false;
            }
        }
    }
}
