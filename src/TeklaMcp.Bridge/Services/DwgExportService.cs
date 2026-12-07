using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Threading;
using Tekla.Structures.Drawing;
using Tekla.Structures.Model.Operations;
using TeklaMcp.Core.Contracts;
using TeklaMcp.Core.Drawings;
using TeklaMcp.Core.Engine;
using TeklaMcp.Core.Output;
using TeklaMcp.Core.Protocol;

namespace TeklaMcp.Bridge.Services
{
    /// <summary>
    /// export_drawings_dwg. Tekla's Open API has no DWG export method; the Export drawings dialog calls
    /// DrawingExport.Dwg.Update.FileIO.DwgFileUpdater.ExportDwgToFile (Tekla bin, .NET 4.8) once per drawing.
    /// The bridge calls the same engine directly, with layer rules from a *.dwgsetting file, so no UI, macro or
    /// Document manager selection is involved. Like the dialog, the engine opens each drawing in the background
    /// and closes it again (without saving - CloseActiveDrawing() is CloseActiveDrawing(false)); therefore no drawing may
    /// be open in Tekla while exporting, and the batch stops whenever a drawing is open. This tool never closes drawings.
    /// </summary>
    internal static class DwgExportService
    {
        public const string SettingsExtension = ".dwgsetting";

        public static OutputResult Export(TeklaSession session, ExportDwgParams p, IProgressSink progress, CancellationToken cancellation)
        {
            session.EnsureModelOpen();
            string modelPath = session.Model.GetInfo().ModelPath;
            DwgExportSettings settings = LoadSettings(p.Settings, modelPath, out string? settingsWarning);
            string versionKey = string.IsNullOrWhiteSpace(p.DwgVersion) ? DwgVersions.ToKey(settings.FileVersion) : DwgVersions.ToKey(p.DwgVersion!);

            OutputJob job = OutputJob.Prepare(session, p, ".dwg");
            job.Result.Warnings.Insert(0, "DWG settings: " + settings.SourcePath + ", AutoCAD " + DwgVersions.ToYear(versionKey) + ".");
            if (settingsWarning != null)
            {
                job.Result.Warnings.Add(settingsWarning);
            }
            else if (settings.UsesBuiltInLayerRules)
            {
                job.Result.Warnings.Add("The settings file has no layer rules; Tekla's standard rule was used (every object on layer 0).");
            }

            if (p.DryRun)
            {
                return job.DryRunResult();
            }

            Drawing? open = session.Drawings.GetActiveDrawing();
            string? openNote = open == null ? null : EngineDrawingTracker.Note(open);
            if (open == null)
            {
                EngineDrawingTracker.OriginOf(null); // drops a stale record of an interrupted export
            }
            else
            {
                throw new BridgeException(ErrorCodes.DrawingOpen,
                    "A drawing is open in Tekla (" + Wildcard.StripBrackets(open.Mark) + "). Close it first: the DWG export opens and closes " +
                    "each drawing in the background and must not touch a drawing you are editing." + (openNote == null ? "" : " " + openNote));
            }

            Action? undoPort = null;
            try
            {
                job.CreateFolders();
                EnsurePresentationServer(job.Result.Warnings, out undoPort);
                ExportBatch(session, job, settings, versionKey, modelPath, progress, cancellation);
                AddNumberingHint(job.Result);
            }
            finally
            {
                undoPort?.Invoke();
                job.Finish();
            }

            return job.Result;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ExportBatch(TeklaSession session, OutputJob job, DwgExportSettings settings, string versionKey, string modelPath,
            IProgressSink progress, CancellationToken cancellation)
        {
            int current = 0;
            string currentMark = "";
            DateTime lastReport = DateTime.MinValue;
            Action<double> engineProgress = value =>
            {
                if (DateTime.UtcNow - lastReport >= TimeSpan.FromSeconds(5))
                {
                    lastReport = DateTime.UtcNow;
                    progress.Report(current, job.Batch.Count, "DWG " + currentMark + " " + value.ToString("0", System.Globalization.CultureInfo.InvariantCulture) + "%");
                }
            };
            string? template = ResolveTemplate(settings, modelPath, job.Result.Warnings);
            var engine = new DwgEngine(settings, versionKey, template, cancellation, engineProgress);
            if (engine.RulesWarning != null)
            {
                job.Result.Warnings.Add(engine.RulesWarning);
            }

            var contentCheck = new ContentCheck(template);
            for (int i = 0; i < job.Batch.Count; i++)
            {
                current = i;
                if (cancellation.IsCancellationRequested)
                {
                    job.Stop(i, "Cancelled before this drawing; the files listed in written are complete.");
                    break;
                }

                // A drawing may be open: opened by the user meanwhile, or left open by a failed export. Never close it
                // (it could be the user's, with unsaved edits): stop and report.
                Drawing? open = ActiveDrawing(session, out bool unknown);
                if (open != null || unknown)
                {
                    string? note = open == null ? null : EngineDrawingTracker.Note(open);
                    job.Stop(i, open != null
                        ? "A drawing is open in Tekla (" + Wildcard.StripBrackets(open.Mark) + "); stopped without touching it. Close it in Tekla and continue with next_offset." +
                          (note == null ? "" : " " + note)
                        : "Could not check whether a drawing is open in Tekla; stopped to be safe.");
                    break;
                }

                var (file, drawing) = job.Batch[i];
                currentMark = Wildcard.StripBrackets(file.Drawing.Mark);
                progress.Report(i, job.Batch.Count, "DWG " + Wildcard.StripBrackets(file.Drawing.Mark));
                string staged = job.StagingPathFor(i);
                string? error = null;
                TeklaTrace.TakeFailures(); // only this drawing's engine failures below
                var swallowed = new EngineErrorTally();
                try
                {
                    ExportOne(engine, drawing, file.Drawing, staged, swallowed);
                }
                catch (Exception ex)
                {
                    error = Describe(ex);
                    Log.Info("DWG export of " + LogText(file.Drawing.Mark) + " failed: " + ex.GetType().Name + ": " + LogText(ex.Message));
                }

                if (error == null)
                {
                    error = contentCheck.EmptyError(staged, file.Drawing.Mark);
                }

                string? engineReport = EngineReport(TeklaTrace.TakeFailures(), swallowed);
                if (engineReport != null)
                {
                    if (error != null)
                    {
                        error += " " + engineReport;
                    }
                    else
                    {
                        job.Result.Warnings.Add("DWG " + currentMark + ": " + engineReport + " The file has content; check that nothing is missing.");
                    }
                }

                job.Commit(file, staged, error);
            }

            contentCheck.ReportUnchecked(job.Result.Warnings);
            progress.Report(job.Batch.Count, job.Batch.Count, "done");
        }

        /// <summary>
        /// One drawing through the engine, with the engine's background drawing recorded (for status after an interruption) and
        /// the exceptions it throws and swallows on this thread counted.
        /// </summary>
        private static void ExportOne(DwgEngine engine, Drawing drawing, DrawingRecord record, string staged, EngineErrorTally swallowed)
        {
            int worker = Thread.CurrentThread.ManagedThreadId;
            EventHandler<FirstChanceExceptionEventArgs> count = (_, e) =>
            {
                if (Thread.CurrentThread.ManagedThreadId != worker)
                {
                    return;
                }

                try
                {
                    swallowed.Add(e.Exception.GetType().FullName ?? e.Exception.GetType().Name, e.Exception.TargetSite?.DeclaringType?.Namespace,
                        e.Exception.Message);
                }
                catch (Exception)
                {
                    // never let diagnostics disturb the export
                }
            };

            EngineDrawingTracker.Opening(record.Id, record.Mark);
            AppDomain.CurrentDomain.FirstChanceException += count;
            try
            {
                engine.Export(drawing, staged);
                // Only a completed export is known to have closed its drawing; after a failure the record stays, and the next
                // status / export removes it once no drawing is open (EngineDrawingTracker.OriginOf(null)).
                EngineDrawingTracker.Closed();
            }
            finally
            {
                AppDomain.CurrentDomain.FirstChanceException -= count;
            }
        }

        /// <summary>Assertion failures and swallowed exceptions of one drawing as one sentence, or null when there were none.</summary>
        private static string? EngineReport(List<string> assertions, EngineErrorTally swallowed)
        {
            var parts = new List<string>();
            if (assertions.Count > 0)
            {
                parts.Add(assertions.Count + " reported internal error(s), first: " + assertions[0]);
            }

            string? exceptions = swallowed.Summary();
            if (exceptions != null)
            {
                parts.Add(swallowed.Count + " swallowed exception(s) (" + exceptions + ")");
            }

            return parts.Count == 0 ? null : "Tekla's DWG engine: " + string.Join("; ", parts) + ".";
        }

        /// <summary>The engine reads drawing lines from Tekla's presentation server; see <see cref="PresentationPort"/>.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void EnsurePresentationServer(List<string> warnings, out Action? undo)
        {
            undo = null;
            int? pid = PresentationPort.TeklaProcessId();
            if (pid == null)
            {
                return; // the server side already refuses to run with zero or several Tekla processes
            }

            try
            {
                warnings.AddRange(PresentationPort.Ensure(pid.Value, out undo));
            }
            catch (Exception ex)
            {
                Log.Info("Presentation server check failed: " + ex.GetType().Name + ": " + LogText(ex.Message));
                warnings.Add("Could not check Tekla's drawing presentation server (" + ex.GetType().Name + "); " +
                             "if the DWG files come out empty, restart Tekla.");
            }
        }

        /// <summary>The active drawing; if it cannot be read, assume one is open (fail closed: stop, touch nothing).</summary>
        private static Drawing? ActiveDrawing(TeklaSession session, out bool unknown)
        {
            unknown = false;
            try
            {
                return session.Drawings.GetActiveDrawing();
            }
            catch (Exception ex)
            {
                Log.Info("Could not read the active drawing: " + ex.Message);
                unknown = true;
                return null;
            }
        }

        private static string LogText(string? s) => (s ?? "").Replace('\r', ' ').Replace('\n', ' ');

        /// <summary>
        /// Refuses DWGs without drawing content: the engine swallows per-object errors, so a written file can still be empty.
        /// A file counts as drawn when it has more non-viewport entities than the layer template it started from.
        /// If the check cannot run at all (Tekla internals changed), files are not saved either (left in staging) and the
        /// result says how many were unchecked.
        /// </summary>
        private sealed class ContentCheck
        {
            private const string EmptyMessage =
                "Tekla's DWG engine wrote a file without drawing content (only the sheet and viewports), so it was not saved. " +
                "The empty file stays in the tool's staging folder for inspection.";

            private readonly string? _templatePath;
            private long? _baseline;
            private string? _unavailable;
            private int _unchecked;

            public ContentCheck(string? templatePath) => _templatePath = templatePath;

            public string? EmptyError(string stagedPath, string mark)
            {
                if (!File.Exists(stagedPath))
                {
                    return null; // Commit reports the missing file.
                }

                if (_unavailable != null)
                {
                    _unchecked++;
                    return UncheckedMessage();
                }

                try
                {
                    long baseline = Baseline();
                    long drawn = DwgContent.CountDrawnEntities(stagedPath);
                    Log.Info("DWG " + LogText(mark) + ": " + drawn + " drawn entities (template " + baseline + ").");
                    return drawn > baseline ? null : EmptyMessage;
                }
                catch (DwgCheckUnavailableException ex)
                {
                    Log.Info("DWG content check unavailable: " + LogText(ex.Message));
                    _unavailable = ex.Message;
                    _unchecked++;
                    return UncheckedMessage();
                }
                catch (Exception ex)
                {
                    Log.Info("DWG read-back of " + LogText(mark) + " failed: " + ex.GetType().Name + ": " + LogText(ex.Message));
                    return "The DWG Tekla wrote could not be read back (" + ex.GetType().Name + ": " + ex.Message +
                           "), so it was not saved. The file stays in the tool's staging folder for inspection.";
                }
            }

            // A DWG that cannot be checked is not reported as written: an empty export looks exactly like a good one.
            private string UncheckedMessage() =>
                "The DWG content check could not run (" + _unavailable + "), so the file was not saved as output; it stays " +
                "in the tool's staging folder. Open it to judge it yourself.";

            public void ReportUnchecked(List<string> warnings)
            {
                if (_unchecked > 0)
                {
                    warnings.Add(_unchecked + " DWG file(s) were not saved because the content check could not run (" +
                                 _unavailable + ").");
                }
            }

            /// <summary>Entities already in the layer template (0 without one): an export must add to them.</summary>
            private long Baseline()
            {
                if (_baseline == null)
                {
                    try
                    {
                        _baseline = _templatePath != null && File.Exists(_templatePath) ? DwgContent.CountDrawnEntities(_templatePath) : 0;
                    }
                    catch (Exception ex) when (!(ex is DwgCheckUnavailableException))
                    {
                        // Without the template's own count an empty export cannot be told apart from the template.
                        throw new DwgCheckUnavailableException("the layer template could not be read: " + ex.GetType().Name + ": " + ex.Message, ex);
                    }
                }

                return _baseline.Value;
            }
        }

        private static string Describe(Exception ex)
        {
            Exception e = ex is System.Reflection.TargetInvocationException && ex.InnerException != null ? ex.InnerException : ex;
            if (e.GetType().Name == "CannotPerformOperationDrawingNotUpToDateException")
            {
                return "Tekla refuses to open this drawing until it is updated (" + e.Message + "). " +
                       "Typical cause: model numbering is not up to date. Updating drawings or running numbering changes the model, " +
                       "so this tool does not do it.";
            }

            return e.GetType().Name + ": " + e.Message;
        }

        private static void AddNumberingHint(OutputResult result)
        {
            if (result.Failed.Count == 0)
            {
                return;
            }

            try
            {
                if (!Operation.IsNumberingUpToDateAll())
                {
                    result.Warnings.Add("Model numbering is not up to date; Tekla will not open assembly/single drawings until numbering " +
                                        "is run in Tekla (a model change – decide yourself).");
                }
            }
            catch (Exception ex)
            {
                Log.Info("numbering check: " + ex.Message);
            }
        }

        // ------------------------------------------------------------------ settings

        internal static DwgExportSettings LoadSettings(string? requested, string modelPath, out string? warning)
        {
            warning = null;
            string name = string.IsNullOrWhiteSpace(requested) ? "standard" : requested!.Trim();
            if (name.StartsWith(@"\\", StringComparison.Ordinal))
            {
                throw new BridgeException(ErrorCodes.InvalidArgument, "settings must be a local file, not a network (UNC) path.");
            }

            if (Path.IsPathRooted(name))
            {
                if (!name.EndsWith(SettingsExtension, StringComparison.OrdinalIgnoreCase) || !File.Exists(name))
                {
                    throw new BridgeException(ErrorCodes.NotFound, "DWG settings file not found: " + name);
                }

                return DwgExportSettings.Parse(File.ReadAllText(name), name);
            }

            if (name.IndexOfAny(new[] { '\\', '/', ':' }) >= 0 || name.Contains(".."))
            {
                throw new BridgeException(ErrorCodes.InvalidArgument, "settings must be a settings name (e.g. \"standard\") or an absolute *.dwgsetting path.");
            }

            string fileName = name.EndsWith(SettingsExtension, StringComparison.OrdinalIgnoreCase) ? name : name + SettingsExtension;
            List<string> folders = SettingsFolders(modelPath);
            string? found = folders.Select(f => Path.Combine(f, fileName)).FirstOrDefault(File.Exists);
            if (found != null)
            {
                return DwgExportSettings.Parse(File.ReadAllText(found), found);
            }

            if (string.Equals(name, "standard", StringComparison.OrdinalIgnoreCase))
            {
                warning = "No standard.dwgsetting found; Tekla default layer rules were used.";
                return DwgExportSettings.Defaults();
            }

            var available = folders.Where(Directory.Exists)
                .SelectMany(f => Directory.EnumerateFiles(f, "*" + SettingsExtension))
                .Select(Path.GetFileNameWithoutExtension).OfType<string>()
                .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n).ToList();
            throw new BridgeException(ErrorCodes.NotFound, "DWG settings '" + name + "' not found.", new { available, searched = folders });
        }

        /// <summary>Model folder (+attributes) first, then XS_PROJECT, XS_FIRM and XS_SYSTEM folders (and their drawing_settings).</summary>
        private static List<string> SettingsFolders(string modelPath)
        {
            var folders = new List<string> { modelPath, Path.Combine(modelPath, "attributes") };
            foreach (string option in new[] { "XS_PROJECT", "XS_FIRM", "XS_SYSTEM" })
            {
                string raw = StatusService.Option(option) ?? "";
                foreach (string part in raw.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    string dir = Environment.ExpandEnvironmentVariables(part.Trim());
                    if (dir.Length == 0)
                    {
                        continue;
                    }

                    folders.Add(dir);
                    folders.Add(Path.Combine(dir, "drawing_settings"));
                }
            }

            return folders.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static string? ResolveTemplate(DwgExportSettings settings, string modelPath, List<string> warnings)
        {
            string? template = DwgEngine.LayerTemplateOf(settings);
            if (string.IsNullOrWhiteSpace(template))
            {
                return null;
            }

            if (template!.StartsWith(@"\\", StringComparison.Ordinal))
            {
                warnings.Add("Layer template on a network path was ignored: " + template);
                return null;
            }

            string candidate = Path.IsPathRooted(template) ? template :
                new[] { Path.GetDirectoryName(settings.SourcePath) ?? "", modelPath }.Select(d => Path.Combine(d, template)).FirstOrDefault(File.Exists) ?? "";
            if (File.Exists(candidate))
            {
                return candidate;
            }

            warnings.Add("Layer template '" + template + "' from the settings was not found; exported without a template.");
            return null;
        }
    }
}
