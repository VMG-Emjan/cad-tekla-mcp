using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Tekla.Structures.Drawing;
using TeklaMcp.Core.Contracts;
using TeklaMcp.Core.Drawings;
using TeklaMcp.Core.Output;
using TeklaMcp.Core.Protocol;

namespace TeklaMcp.Bridge.Services
{
    /// <summary>
    /// Shared plumbing for PDF/DWG output: validate the folder (also its real, link-resolved location), select and plan,
    /// enforce the overwrite policy, let Tekla write into a private staging folder inside output_dir, then move each file
    /// to its final name. Tekla therefore never sees an existing file (no overwrite dialogs) and nothing lands outside
    /// output_dir. The only thing ever removed is the tool's own staging folder, and only when it is empty.
    /// </summary>
    internal sealed class OutputJob
    {
        public const int MaxBatch = 500;
        private const string StagingPrefix = ".tekla-mcp-staging-";
        private const int MaxListedWarnings = 20;

        private readonly OutputPathRules _rules;
        private readonly Dictionary<PlannedFile, int> _planIndex = new Dictionary<PlannedFile, int>();

        private OutputJob(OutputOptions options, string outputDir, string extension, OutputPathRules rules)
        {
            Options = options;
            OutputDir = outputDir;
            Extension = extension;
            _rules = rules;
        }

        public OutputOptions Options { get; }
        public string OutputDir { get; }
        public string Extension { get; }
        public string StagingDir { get; private set; } = "";
        public List<(PlannedFile File, Drawing Drawing)> Batch { get; } = new List<(PlannedFile, Drawing)>();
        public OutputResult Result { get; } = new OutputResult();

        public static OutputJob Prepare(TeklaSession session, OutputOptions options, string extension)
        {
            OutputPathRules rules = OutputPathRules.FromEnvironment();
            string dir = OutputDirectoryPolicy.Normalize(options.OutputDir, rules);
            var job = new OutputJob(options, dir, extension, rules);
            job.Result.OutputDir = dir;
            job.Result.DryRun = options.DryRun;
            OutputNaming.Validate(options.NameTemplate);

            var selected = DrawingService.Select(session, options.Selection, job.Result.Warnings);
            if (options.NameTemplate.IndexOf("{plot_file_name}", StringComparison.Ordinal) >= 0)
            {
                foreach (var s in selected)
                {
                    DrawingService.Enrich(s.Drawing, s.Record, includePlotFileName: true, includeSheetSize: false);
                }

                int missing = selected.Count(s => string.IsNullOrEmpty(s.Record.PlotFileName));
                if (missing > 0)
                {
                    job.Result.Warnings.Add(missing + " drawing(s) have no Tekla plot file name; their files are named after the mark.");
                }
            }

            var drawingsById = selected.ToDictionary(s => s.Record.Id, s => s.Drawing, StringComparer.OrdinalIgnoreCase);
            OutputPlan plan = OutputPlanner.Plan(selected.Select(s => s.Record).ToList(), options, dir, extension, File.Exists);
            List<PlannedFile> window = Paging.Window(plan.Files, options.Offset, options.Limit, MaxBatch, out int? next);
            List<PlannedFile> work = OutputPlanner.EnsureWritable(plan, window, options.Overwrite, options.SkipExisting, out List<PlannedFile> skipped);

            for (int k = 0; k < plan.Files.Count; k++)
            {
                job._planIndex[plan.Files[k]] = k;
            }

            job.Result.Selected = plan.Files.Count;
            job.Result.Offset = options.Offset;
            job.Result.NextOffset = next;
            job.Result.Skipped.AddRange(skipped.Select(ToOutputFile));
            foreach (PlannedFile f in work)
            {
                job.Batch.Add((f, drawingsById[f.Drawing.Id]));
            }

            List<PlannedFile> outdated = work.Where(f => !f.Drawing.IsUpToDate).ToList();
            foreach (PlannedFile f in outdated.Take(MaxListedWarnings))
            {
                job.Result.Warnings.Add("Drawing " + Wildcard.StripBrackets(f.Drawing.Mark) + " is not up to date (" + f.Drawing.UpToDateStatus +
                                        "); it is output as it is.");
            }

            if (outdated.Count > MaxListedWarnings)
            {
                job.Result.Warnings.Add("... and " + (outdated.Count - MaxListedWarnings) + " more drawings that are not up to date.");
            }

            job.ReportLeftoverStaging();
            return job;
        }

        public OutputResult DryRunResult()
        {
            foreach (var (file, _) in Batch)
            {
                Result.Written.Add(ToOutputFile(file));
            }

            Result.Processed = Batch.Count;
            Result.Warnings.Add("Dry run: nothing was written.");
            return Result;
        }

        /// <summary>Creates output and staging folders and checks that their REAL location is still allowed.</summary>
        public void CreateFolders()
        {
            CheckBeforeCreate(OutputDir);
            Directory.CreateDirectory(OutputDir);
            CheckPhysical(OutputDir);
            foreach (string folder in Batch.Select(b => Path.GetDirectoryName(b.File.FullPath)!).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                CheckBeforeCreate(folder);
                Directory.CreateDirectory(folder);
                CheckPhysical(folder);
            }

            StagingDir = Path.Combine(OutputDir, StagingPrefix + DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N"));
            if (Directory.Exists(StagingDir))
            {
                throw new BridgeException(ErrorCodes.OutputConflict, "Staging folder already exists: " + StagingDir);
            }

            DirectoryInfo info = Directory.CreateDirectory(StagingDir);
            info.Attributes |= FileAttributes.Hidden;
            CheckPhysical(StagingDir);
        }

        /// <summary>
        /// Before creating a folder: resolve the nearest EXISTING ancestor to its real location (following links) and check
        /// that the folder would be created in an allowed place, so a junction higher up cannot redirect the creation.
        /// </summary>
        private void CheckBeforeCreate(string folder)
        {
            string? existing = folder;
            while (existing != null && !Directory.Exists(existing))
            {
                existing = Path.GetDirectoryName(existing);
            }

            if (existing == null)
            {
                return;
            }

            string rest = folder.Substring(existing.Length).TrimStart('\\', '/');
            string realTarget = rest.Length == 0 ? NativeMethods.FinalPath(existing) : Path.Combine(NativeMethods.FinalPath(existing), rest);
            OutputDirectoryPolicy.CheckRoots(realTarget, _rules);
        }

        /// <summary>A folder must not be a link, and its real path must be inside output_dir's real path and allowed.</summary>
        private void CheckPhysical(string folder)
        {
            if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0)
            {
                throw new BridgeException(ErrorCodes.InvalidArgument, "Output folders must not be junctions or symbolic links: " + folder);
            }

            string real = NativeMethods.FinalPath(folder);
            OutputDirectoryPolicy.CheckRoots(real, _rules);
            string realRoot = NativeMethods.FinalPath(OutputDir);
            if (!OutputDirectoryPolicy.IsWithin(realRoot, real))
            {
                throw new BridgeException(ErrorCodes.InvalidArgument, "Output folder resolves outside output_dir: " + folder + " -> " + real);
            }
        }

        public string StagingPathFor(int index) => Path.Combine(StagingDir, (index + 1).ToString("D5") + Extension);

        /// <summary>
        /// Waits until <paramref name="path"/> is complete: non-empty, size unchanged for ~1 s, no other process holds it,
        /// and (for PDF) it ends with %%EOF. Returns false at the deadline.
        /// </summary>
        public static bool WaitForFile(string path, TimeSpan timeout, bool isPdf)
        {
            DateTime end = DateTime.UtcNow + timeout;
            long lastSize = -1;
            int stableChecks = 0;
            while (DateTime.UtcNow < end)
            {
                if (File.Exists(path))
                {
                    long size = new FileInfo(path).Length;
                    stableChecks = size > 0 && size == lastSize ? stableChecks + 1 : 0;
                    lastSize = size;
                    if (stableChecks >= 4 && IsReleased(path) && (!isPdf || EndsWithPdfTrailer(path)))
                    {
                        return true;
                    }
                }

                Thread.Sleep(250);
            }

            return false;
        }

        private static bool IsReleased(string path)
        {
            try
            {
                using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    return true;
                }
            }
            catch (IOException)
            {
                return false;
            }
        }

        private static bool EndsWithPdfTrailer(string path)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                int tail = (int)Math.Min(2048, fs.Length);
                fs.Seek(-tail, SeekOrigin.End);
                var buffer = new byte[tail];
                int read = fs.Read(buffer, 0, tail);
                return Encoding.ASCII.GetString(buffer, 0, read).Contains("%%EOF");
            }
        }

        /// <summary>Moves a staged file to its final name. Records success or failure in <see cref="Result"/>.</summary>
        public void Commit(PlannedFile file, string stagedPath, string? producerError)
        {
            try
            {
                if (producerError != null || !File.Exists(stagedPath) || new FileInfo(stagedPath).Length == 0)
                {
                    Fail(file, producerError ?? "Tekla did not produce the file.");
                    return;
                }

                CheckPhysical(Path.GetDirectoryName(file.FullPath)!);
                bool existed = File.Exists(file.FullPath);
                if (existed && !Options.Overwrite)
                {
                    Fail(file, "Target appeared during the run and overwrite=false; it was left untouched: " + file.FullPath);
                    return;
                }

                if (existed)
                {
                    File.Replace(stagedPath, file.FullPath, destinationBackupFileName: null);
                }
                else
                {
                    File.Move(stagedPath, file.FullPath);
                }

                OutputFile written = ToOutputFile(file);
                written.Existed = existed;
                Result.Written.Add(written);
            }
            catch (Exception ex)
            {
                Fail(file, "Could not move the file into place (is the target open in another program?): " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        public void Fail(PlannedFile file, string error) =>
            Result.Failed.Add(new OutputFailure { DrawingId = file.Drawing.Id, Mark = Wildcard.StripBrackets(file.Drawing.Mark), Error = error });

        /// <summary>Marks the run as stopped and lists the drawings of this batch that were not attempted.</summary>
        public void Stop(int nextIndex, string reason)
        {
            Result.Stopped = true;
            Result.StopReason = reason;
            if (nextIndex < Batch.Count)
            {
                // Continue exactly at the first drawing that was not attempted.
                Result.NextOffset = _planIndex[Batch[nextIndex].File];
            }

            Result.NotAttempted.AddRange(Batch.Skip(nextIndex).Select(b => Wildcard.StripBrackets(b.File.Drawing.Mark) + " (" + b.File.Drawing.Id + ")"));
        }

        /// <summary>Always called (finally): removes the staging folder if it is empty, otherwise reports it.</summary>
        public OutputResult Finish()
        {
            Result.Processed = Result.Written.Count + Result.Failed.Count;
            try
            {
                if (StagingDir.Length > 0 && Directory.Exists(StagingDir))
                {
                    if (!Directory.EnumerateFileSystemEntries(StagingDir).Any())
                    {
                        Directory.Delete(StagingDir, recursive: false);
                    }
                    else
                    {
                        Result.Warnings.Add("Intermediate files were left in " + StagingDir + " (not deleted).");
                    }
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                Result.Warnings.Add("Could not remove the empty staging folder " + StagingDir + ": " + ex.Message);
            }

            return Result;
        }

        /// <summary>Staging folders from interrupted runs are reported (never deleted automatically).</summary>
        private void ReportLeftoverStaging()
        {
            try
            {
                if (!Directory.Exists(OutputDir))
                {
                    return;
                }

                List<string> leftovers = Directory.EnumerateDirectories(OutputDir, StagingPrefix + "*").ToList();
                if (leftovers.Count > 0)
                {
                    Result.Warnings.Add("Found " + leftovers.Count + " staging folder(s) from interrupted runs (hidden, may contain partial files): " +
                                        string.Join("; ", leftovers.Take(5)));
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                Log.Info("staging scan: " + ex.Message);
            }
        }

        private static OutputFile ToOutputFile(PlannedFile f) => new OutputFile
        {
            DrawingId = f.Drawing.Id,
            Kind = f.Drawing.Kind,
            Mark = Wildcard.StripBrackets(f.Drawing.Mark),
            Name = f.Drawing.Name,
            Path = f.FullPath,
            Existed = f.Exists,
        };
    }
}
