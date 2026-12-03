using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Tekla.Structures.Model.Operations;
using TeklaMcp.Core.Contracts;
using TeklaMcp.Core.Macros;
using TeklaMcp.Core.Protocol;

namespace TeklaMcp.Bridge.Services
{
    /// <summary>
    /// run_macro. A static scan cannot prove a C# macro harmless, so only macros the USER approved run:
    ///   1. find the file in the model's macros folder or Tekla's XS_MACRO_DIRECTORY (modeling/drawings);
    ///   2. read its bytes once and hash them (SHA-256);
    ///   3. refuse unless the hash is on the user's allow-list (no tool can add to it);
    ///   4. run exactly those bytes: they are copied to a private folder and Tekla gets that absolute path, so a file
    ///      swapped after the check or a same-named macro elsewhere cannot run instead.
    /// </summary>
    internal static class MacroService
    {
        public const int MaxTimeoutSeconds = 3600;

        public static RunMacroResult Run(TeklaSession session, RunMacroParams p, CancellationToken cancellation)
        {
            session.EnsureModelOpen();
            string name = MacroPolicy.ValidateName(p.Name);
            string scope = MacroPolicy.ValidateScope(p.Scope);
            if (p.TimeoutSeconds < 1 || p.TimeoutSeconds > MaxTimeoutSeconds)
            {
                throw new BridgeException(ErrorCodes.InvalidArgument, "timeout_seconds must be between 1 and " + MaxTimeoutSeconds + ".");
            }

            List<string> folders = MacroFolders(session.Model.GetInfo().ModelPath, scope);
            List<string> found = folders.Select(f => Path.Combine(f, name)).Where(File.Exists).ToList();
            if (found.Count == 0)
            {
                throw new BridgeException(ErrorCodes.NotFound, "Macro '" + name + "' not found in the " + scope + " macro folders.",
                    new { searched = folders, available = Available(folders) });
            }

            string path = found[0];
            byte[] content = File.ReadAllBytes(path);
            string sha = MacroAllowList.Sha256Hex(content);
            List<string> different = found.Skip(1).Where(f => MacroAllowList.Sha256Hex(File.ReadAllBytes(f)) != sha).ToList();
            if (different.Count > 0)
            {
                throw new BridgeException(ErrorCodes.InvalidArgument,
                    "Different macros named '" + name + "' exist in several folders; rename one so it is clear which should run.",
                    new { macros = found });
            }

            MacroAllowList allow = MacroAllowList.Load(MacroAllowList.DefaultPath());
            List<MacroFinding> findings = MacroPolicy.Scan(System.Text.Encoding.UTF8.GetString(content));
            if (!allow.Contains(sha))
            {
                throw new BridgeException(ErrorCodes.MacroNotApproved,
                    "Macro '" + name + "' is not on the approved list, so it was not run. A macro can do anything in Tekla (save, modify, " +
                    "delete), so the user must review it and approve it by adding the line below to " + allow.Path + ".",
                    new { macro = path, sha256 = sha, allowlist_file = allow.Path, add_line = MacroAllowList.EntryLine(sha, path), scan_findings = findings });
            }

            if (Operation.IsMacroRunning())
            {
                throw new BridgeException(ErrorCodes.TeklaBusy, "Another macro is running in Tekla; try again when it has finished.");
            }

            string runPath = PrivateCopy(content, sha, name);

            // Hold the verified copy open (others may read, nobody may write or delete) until Tekla has run it.
            using var pin = new FileStream(runPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            var pinnedBytes = new byte[pin.Length];
            int read = 0;
            while (read < pinnedBytes.Length)
            {
                int n = pin.Read(pinnedBytes, read, pinnedBytes.Length - read);
                if (n == 0)
                {
                    break;
                }

                read += n;
            }

            if (MacroAllowList.Sha256Hex(pinnedBytes) != sha)
            {
                throw new BridgeException(ErrorCodes.MacroNotApproved, "The private macro copy changed before it could run; nothing was run.");
            }

            var result = new RunMacroResult { MacroPath = path, Sha256 = sha };
            if (findings.Count > 0)
            {
                result.Notes.Add("Approved macro; the advisory scan noted: " + string.Join("; ", findings.Select(f => "line " + f.Line + " " + f.Rule).Take(10)));
            }

            var watch = Stopwatch.StartNew();
            result.Started = Operation.RunMacro(NativeMethods.ShortPath(runPath));
            if (!result.Started)
            {
                throw new BridgeException(ErrorCodes.TeklaApiFailed, "Tekla refused to start the macro: " + runPath);
            }

            if (p.Wait)
            {
                result.Completed = WaitForMacro(TimeSpan.FromSeconds(p.TimeoutSeconds), cancellation);
                result.StillRunning = !result.Completed;
                if (result.StillRunning)
                {
                    result.Notes.Add("The macro is still running in Tekla; it was not stopped.");
                }
            }
            else
            {
                result.StillRunning = SafeIsMacroRunning();
                result.Notes.Add("Not waited for completion (wait=false).");
            }

            result.ElapsedMs = watch.ElapsedMilliseconds;
            return result;
        }

        /// <summary>Waits until Tekla reports that no macro is running (or timeout / cancellation).</summary>
        public static bool WaitForMacro(TimeSpan timeout, CancellationToken cancellation)
        {
            DateTime end = DateTime.UtcNow + timeout;
            Thread.Sleep(300);
            while (DateTime.UtcNow < end && !cancellation.IsCancellationRequested)
            {
                if (!SafeIsMacroRunning())
                {
                    return true;
                }

                Thread.Sleep(250);
            }

            return !SafeIsMacroRunning();
        }

        private static bool SafeIsMacroRunning()
        {
            try
            {
                return Operation.IsMacroRunning();
            }
            catch (Exception ex)
            {
                Log.Info("IsMacroRunning: " + ex.Message);
                return true;
            }
        }

        /// <summary>Model folder macros first, then XS_MACRO_DIRECTORY entries; scope sub folder; existing only.</summary>
        public static List<string> MacroFolders(string modelPath, string scope)
        {
            var roots = new List<string> { Path.Combine(modelPath, "macros") };
            string raw = StatusService.Option("XS_MACRO_DIRECTORY") ?? "";
            roots.AddRange(raw.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(d => Environment.ExpandEnvironmentVariables(d.Trim()))
                .Where(d => d.Length > 0));
            return roots.Select(d => Path.Combine(d, scope))
                .Where(Directory.Exists)
                .Select(d => Path.GetFullPath(d))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>Copies the approved bytes to %LOCALAPPDATA%\TeklaMcp\macro-run\&lt;sha&gt;\name (content-addressed).</summary>
        private static string PrivateCopy(byte[] content, string sha, string name)
        {
            string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TeklaMcp", "macro-run", sha);
            Directory.CreateDirectory(folder);
            string target = Path.Combine(folder, name);
            if (!File.Exists(target) || MacroAllowList.Sha256Hex(File.ReadAllBytes(target)) != sha)
            {
                File.WriteAllBytes(target, content);
            }

            return target;
        }

        private static List<string> Available(IEnumerable<string> folders) =>
            folders.SelectMany(f => Directory.EnumerateFiles(f, "*.cs")).Select(Path.GetFileName).OfType<string>()
                .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n).Take(300).ToList();
    }
}
