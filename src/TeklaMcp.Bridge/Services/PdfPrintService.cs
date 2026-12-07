using System;
using System.IO;
using System.Threading;
using Tekla.Structures.Drawing;
using TeklaMcp.Core.Contracts;
using TeklaMcp.Core.Drawings;
using TeklaMcp.Core.Output;
using TeklaMcp.Core.Protocol;

namespace TeklaMcp.Bridge.Services
{
    /// <summary>
    /// print_drawings_pdf via DrawingHandler.PrintDrawing(drawing, DPMPrinterAttributes, file) into staging. Tekla opens the drawing
    /// in the background, runs DPMPrinterCommand.exe (which reads the lines from the drawing presentation server, see
    /// <see cref="PresentationPort"/>) and closes the drawing again without saving. If the printer cannot reach that server it
    /// exits without a file and without an error, so the port is made reachable before the job.
    /// </summary>
    internal static class PdfPrintService
    {
        // PrintDrawing returns only after DPMPrinterCommand has exited, so the file is already there or will never come.
        private static readonly TimeSpan FileWait = TimeSpan.FromSeconds(30);

        private const string PrinterLogHint = @"Tekla's printer log is %LOCALAPPDATA%\Trimble\Tekla Structures\<version>\Logs\DPMPrinter-<pid>.log";

        public static OutputResult Print(TeklaSession session, PrintPdfParams p, IProgressSink progress, CancellationToken cancellation)
        {
            session.EnsureModelOpen();
            DPMPrinterAttributes attributes = BuildAttributes(p);
            OutputJob job = OutputJob.Prepare(session, p, ".pdf");
            if (p.DryRun)
            {
                return job.DryRunResult();
            }

            EngineDrawingTracker.ThrowIfDrawingOpen(session, "PDF printing");

            int uncheckable = 0;
            Action? undoPort = null;
            try
            {
                job.CreateFolders();
                PresentationPort.EnsureForJob(job.Result.Warnings, PresentationPort.PdfEffect, out undoPort);
                for (int i = 0; i < job.Batch.Count; i++)
                {
                    if (cancellation.IsCancellationRequested)
                    {
                        job.Stop(i, "Cancelled before this drawing; the files listed in written are complete.");
                        break;
                    }

                    // Tekla's PrintDrawing would switch away from a drawing opened meanwhile: stop instead.
                    string? openStop = EngineDrawingTracker.StopReasonIfDrawingOpen(session);
                    if (openStop != null)
                    {
                        job.Stop(i, openStop);
                        break;
                    }

                    var (file, drawing) = job.Batch[i];
                    progress.Report(i, job.Batch.Count, "PDF " + Wildcard.StripBrackets(file.Drawing.Mark));
                    string staged = job.StagingPathFor(i);
                    string? error = PrintOne(session, drawing, file.Drawing, attributes, staged);
                    if (error == null)
                    {
                        error = ContentError(staged, Wildcard.StripBrackets(file.Drawing.Mark), ref uncheckable);
                    }

                    job.Commit(file, staged, error);
                }

                if (uncheckable > 0)
                {
                    job.Result.Warnings.Add(uncheckable + " PDF file(s) could not be checked for drawing content (no readable content " +
                                            "stream); they were saved - open one to make sure it is not empty.");
                }

                DwgExportService.AddNumberingHint(job.Result); // same refusal as DWG: Tekla opens no drawing until numbering is run
                progress.Report(job.Batch.Count, job.Batch.Count, "done");
            }
            finally
            {
                undoPort?.Invoke();
                job.Finish();
            }

            return job.Result;
        }

        private static string? PrintOne(TeklaSession session, Drawing drawing, DrawingRecord info, DPMPrinterAttributes attributes, string staged)
        {
            try
            {
                // PrintDrawing opens the drawing in the background; recorded so an interrupted job's leftover can be recognised.
                EngineDrawingTracker.Opening(info.Id, info.Mark);
                bool printed = session.Drawings.PrintDrawing(drawing, attributes, staged);
                if (printed || EngineDrawingTracker.StopReasonIfDrawingOpen(session) == null)
                {
                    EngineDrawingTracker.Closed(); // PrintDrawing closed it again; after a failure the record stays while one is open
                }

                if (!printed)
                {
                    return "Tekla PrintDrawing returned false (Tekla could not open the drawing or start its PDF printer).";
                }

                return OutputJob.WaitForFile(staged, FileWait, isPdf: true)
                    ? null
                    : "Tekla's PDF printer finished without writing a file (usually: it could not reach Tekla's drawing presentation " +
                      "server - see the warnings; restarting Tekla helps). " + PrinterLogHint + ".";
            }
            catch (Exception ex)
            {
                return "PrintDrawing failed: " + ex.Message;
            }
        }

        /// <summary>
        /// Refuses a PDF in which nothing is drawn (like the DWG check: "the file exists" is not "the drawing is in it").
        /// A PDF whose content streams cannot be read is kept and counted, since the check is a heuristic.
        /// </summary>
        private static string? ContentError(string staged, string mark, ref int uncheckable)
        {
            try
            {
                PdfContentReport report = PdfContent.Analyze(File.ReadAllBytes(staged));
                Log.Info("PDF " + mark + ": " + report.DrawingOperators + " drawing operators in " + report.DecodedStreams + "/" +
                         report.Streams + " streams.");
                if (!report.Checked)
                {
                    uncheckable++;
                    return null;
                }

                return report.HasDrawing
                    ? null
                    : "Tekla printed a PDF without drawing content (empty sheet), so it was not saved. The file stays in the tool's " +
                      "staging folder for inspection.";
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                return "The printed PDF could not be read back (" + ex.Message + "), so it was not saved.";
            }
        }

        internal static DPMPrinterAttributes BuildAttributes(PrintPdfParams p) => new DPMPrinterAttributes
        {
            OutputType = DotPrintOutputType.PDF,
            PaperSize = ParseEnum<DotPrintPaperSize>(p.PaperSize, "paper_size"),
            ColorMode = ParseEnum<DotPrintColor>(p.Color, "color"),
            Orientation = ParseEnum<DotPrintOrientationType>(p.Orientation, "orientation"),
            ScalingMethod = DotPrintScalingType.Auto,
            ScaleFactor = 1.0,
            NumberOfCopies = 1,
            OpenFileWhenFinished = false,
            PrintToMultipleSheet = DotPrintToMultipleSheet.Off,
        };

        private static T ParseEnum<T>(string? value, string parameter) where T : struct
        {
            string normalized = (value ?? "").Replace("_", "").Replace(" ", "").Replace("-", "");
            if (normalized.Equals("grayscale", StringComparison.OrdinalIgnoreCase))
            {
                normalized = "GreyScale";
            }

            if (normalized.Length > 0 && Enum.TryParse(normalized, ignoreCase: true, out T parsed) && Enum.IsDefined(typeof(T), parsed))
            {
                return parsed;
            }

            throw new BridgeException(ErrorCodes.InvalidArgument,
                parameter + " must be one of: " + string.Join(", ", Enum.GetNames(typeof(T))) + " (got '" + value + "').");
        }
    }
}
