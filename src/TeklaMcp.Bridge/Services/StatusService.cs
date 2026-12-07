using System;
using System.Diagnostics;
using Tekla.Structures;
using Tekla.Structures.Drawing;
using Tekla.Structures.Model;
using TeklaMcp.Core.Contracts;
using TeklaMcp.Core.Engine;

namespace TeklaMcp.Bridge.Services
{
    /// <summary>tekla_status: connection, version, open model and a few advanced options. Read-only.</summary>
    internal static class StatusService
    {
        public static BridgeStatus Read(TeklaSession session)
        {
            var status = new BridgeStatus { BridgeProcessId = Process.GetCurrentProcess().Id };
            status.Connected = Try(() => session.Model.GetConnectionStatus(), false);
            if (!status.Connected)
            {
                // A bridge started before Tekla was ready never reconnects; this error makes the server retry once with a new one.
                throw new TeklaMcp.Core.Protocol.BridgeException(TeklaMcp.Core.Protocol.ErrorCodes.TeklaNotConnected,
                    "Tekla Structures is running but the Open API is not reachable (still starting, a dialog is open, or no model).");
            }

            status.TeklaVersion = Try(TeklaStructuresInfo.GetCurrentProgramVersion, null);
            status.BuildNumber = Try(TeklaStructuresInfo.GetBuildNumber, null);

            ModelInfo? info = Try(() => session.Model.GetInfo(), null);
            if (string.IsNullOrEmpty(info?.ModelPath))
            {
                // Also seen when this bridge is still attached to an earlier (closed) Tekla session: retry with a new bridge.
                throw new TeklaMcp.Core.Protocol.BridgeException(TeklaMcp.Core.Protocol.ErrorCodes.TeklaNotConnected,
                    "Tekla Structures is running but no model is open (or the Open API is not ready yet).");
            }

            if (info != null)
            {
                status.ModelName = info.ModelName;
                status.ModelPath = info.ModelPath;
                status.SharedModel = info.SharedModel;
                status.SingleUserModel = info.SingleUserModel;
                status.CurrentPhase = info.CurrentPhase;
            }

            ProjectInfo? project = Try(() => session.Model.GetProjectInfo(), null);
            if (project != null)
            {
                status.ProjectName = project.Name;
                status.ProjectNumber = project.ProjectNumber;
            }

            Drawing? open = Try(() => session.Drawings.GetActiveDrawing(), null);
            if (open != null)
            {
                status.OpenDrawing = (open.GetType().Name + " " + open.Mark + " " + open.Name).Trim();
                status.OpenDrawingOrigin = Try(() => OriginName(EngineDrawingTracker.OriginOf(open)), "unknown");
                status.OpenDrawingNote = Try(() => EngineDrawingTracker.Note(open), null);
            }
            else
            {
                Try(() => EngineDrawingTracker.OriginOf(null), OpenDrawingOrigin.Unknown); // drops a stale record
            }

            status.MacroDirectory = Option("XS_MACRO_DIRECTORY");
            status.PlotDirectory = Option("XS_DRAWING_PLOT_FILE_DIRECTORY");
            return status;
        }

        private static string OriginName(OpenDrawingOrigin origin) => origin switch
        {
            OpenDrawingOrigin.LeftByInterruptedExport => "left_by_interrupted_export",
            OpenDrawingOrigin.ExportRunning => "export_running",
            _ => "unknown",
        };

        public static string? Option(string name)
        {
            string value = "";
            return Try(() => TeklaStructuresSettings.GetAdvancedOption(name, ref value), false) ? value : null;
        }

        private static T Try<T>(Func<T> action, T fallback)
        {
            try
            {
                return action();
            }
            catch (Exception ex)
            {
                Log.Info("status: " + ex.GetType().Name + ": " + ex.Message);
                return fallback;
            }
        }
    }
}
