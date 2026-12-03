using System;
using System.Diagnostics;
using System.Text.Json;
using System.Threading;
using Tekla.Structures.Drawing;
using Tekla.Structures.Model;
using TeklaMcp.Bridge.Services;
using TeklaMcp.Core.Contracts;
using TeklaMcp.Core.Protocol;

namespace TeklaMcp.Bridge
{
    /// <summary>Dispatches bridge methods to the read-only / output-only services.</summary>
    internal sealed class TeklaHandler : IBridgeHandler
    {
        private readonly TeklaSession _session = new TeklaSession();

        public object? Handle(string method, JsonElement? parameters, IProgressSink progress, CancellationToken cancellation)
        {
            switch (method)
            {
                case BridgeMethods.Ping:
                    return new { pong = true, pid = Process.GetCurrentProcess().Id };
                case BridgeMethods.Status:
                    return StatusService.Read(_session);
                case BridgeMethods.ListDrawings:
                    return DrawingService.List(_session, Json.Deserialize<ListDrawingsParams>(parameters));
                case BridgeMethods.PrintPdf:
                    return PdfPrintService.Print(_session, Json.Deserialize<PrintPdfParams>(parameters), progress, cancellation);
                case BridgeMethods.ExportDwg:
                    return DwgExportService.Export(_session, Json.Deserialize<ExportDwgParams>(parameters), progress, cancellation);
                case BridgeMethods.ListViews:
                    return ViewService.List(_session, Json.Deserialize<ListViewsParams>(parameters));
                case BridgeMethods.GetView:
                    return ViewService.Get(_session, Json.Deserialize<GetViewParams>(parameters));
                case BridgeMethods.QueryParts:
                    return PartService.Query(_session, Json.Deserialize<QueryPartsParams>(parameters), cancellation);
                case BridgeMethods.RunMacro:
                    return MacroService.Run(_session, Json.Deserialize<RunMacroParams>(parameters), cancellation);
                default:
                    throw new BridgeException(ErrorCodes.UnknownMethod, "Unknown bridge method: " + method);
            }
        }
    }

    /// <summary>Lazily created Tekla API handles plus the connection check every service starts with.</summary>
    internal sealed class TeklaSession
    {
        private Model? _model;
        private DrawingHandler? _drawingHandler;

        public Model Model => _model ??= new Model();

        public DrawingHandler Drawings => _drawingHandler ??= new DrawingHandler();

        /// <summary>Throws TEKLA_NOT_CONNECTED unless a model is open in a reachable Tekla.</summary>
        public void EnsureModelOpen()
        {
            bool connected;
            try
            {
                connected = Model.GetConnectionStatus();
            }
            catch (Exception ex)
            {
                throw new BridgeException(ErrorCodes.TeklaNotConnected, "Cannot connect to Tekla Structures: " + ex.Message);
            }

            if (!connected)
            {
                throw new BridgeException(ErrorCodes.TeklaNotConnected,
                    "Tekla Structures is not reachable through the Open API (is it running and fully started?).");
            }

            string path = Model.GetInfo()?.ModelPath ?? "";
            if (path.Length == 0)
            {
                throw new BridgeException(ErrorCodes.TeklaNotConnected, "Tekla Structures is running but no model is open.");
            }
        }
    }
}
