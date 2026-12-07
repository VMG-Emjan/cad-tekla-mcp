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
    /// <summary>print_drawings_pdf via DrawingHandler.PrintDrawing(drawing, DPMPrinterAttributes, file) into staging.</summary>
    internal static class PdfPrintService
    {
        private static readonly TimeSpan FileWait = TimeSpan.FromSeconds(120);

        public static OutputResult Print(TeklaSession session, PrintPdfParams p, IProgressSink progress, CancellationToken cancellation)
        {
            session.EnsureModelOpen();
            DPMPrinterAttributes attributes = BuildAttributes(p);
            OutputJob job = OutputJob.Prepare(session, p, ".pdf");
            if (p.DryRun)
            {
                return job.DryRunResult();
            }

            int uncheckable = 0;
            try
            {
                job.CreateFolders();
                for (int i = 0; i < job.Batch.Count; i++)
                {
                    if (cancellation.IsCancellationRequested)
                    {
                        job.Stop(i, "Cancelled before this drawing; the files listed in written are complete.");
                        break;
                    }

                    var (file, drawing) = job.Batch[i];
                    progress.Report(i, job.Batch.Count, "PDF " + Wildcard.StripBrackets(file.Drawing.Mark));
                    string staged = job.StagingPathFor(i);
                    string? error = PrintOne(session, drawing, attributes, staged);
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

                progress.Report(job.Batch.Count, job.Batch.Count, "done");
            }
            finally
            {
                job.Finish();
            }

            return job.Result;
        }

        private static string? PrintOne(TeklaSession session, Drawing drawing, DPMPrinterAttributes attributes, string staged)
        {
            try
            {
                if (!session.Drawings.PrintDrawing(drawing, attributes, staged))
                {
                    return "Tekla PrintDrawing returned false.";
                }

                return OutputJob.WaitForFile(staged, FileWait, isPdf: true)
                    ? null
                    : "No complete PDF appeared within " + FileWait.TotalSeconds + " s (it may still be printing; nothing was replaced).";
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
